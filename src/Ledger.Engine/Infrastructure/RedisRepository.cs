using StackExchange.Redis;
using Ledger.Core.Enums;

namespace Ledger.Engine.Infrastructure;

/// <summary>
/// Repository for interacting with Redis for account balances and transactions.
/// </summary>
public interface IRedisRepository
{
    Task<TransactionResult> ExecuteTransferAsync(
        string transactionId,
        string fromAccount,
        string toAccount,
        decimal amount,
        int idempotencyExpirySeconds = 86400);

    Task<decimal> GetBalanceAsync(string accountId);
    Task SetBalanceAsync(string accountId, decimal balance);
}

public class RedisRepository : IRedisRepository
{
    private readonly IDatabase _database;
    private readonly string _luaScript;
    private readonly ILogger<RedisRepository> _logger;

    public RedisRepository(IConnectionMultiplexer redis, ILogger<RedisRepository> logger)
    {
        _database = redis.GetDatabase();
        _logger = logger;
        
        // Load the Lua script from file
        var scriptPath = Path.Combine(AppContext.BaseDirectory, "Scripts", "atomic_transfer.lua");
        if (File.Exists(scriptPath))
        {
            _luaScript = File.ReadAllText(scriptPath);
        }
        else
        {
            _logger.LogWarning("Lua script not found at {Path}, using embedded script", scriptPath);
            // Fallback to embedded script if file not found
            _luaScript = GetEmbeddedScript();
        }
    }

    public async Task<TransactionResult> ExecuteTransferAsync(
        string transactionId,
        string fromAccount,
        string toAccount,
        decimal amount,
        int idempotencyExpirySeconds = 86400)
    {
        try
        {
            // Prepare Redis keys
            var keys = new RedisKey[]
            {
                $"account:{fromAccount}",
                $"account:{toAccount}",
                $"tx:{transactionId}"
            };

            // Prepare arguments (amount in cents as integer, expiry in seconds)
            var values = new RedisValue[]
            {
                amount.ToString("F2"),  // Amount as string
                idempotencyExpirySeconds.ToString()  // Expiry in seconds
            };

            // Execute Lua script atomically
            var preparedScript = LuaScript.Prepare(_luaScript);
            var result = await _database.ScriptEvaluateAsync(preparedScript, keys, values);

            var resultCode = (int)result;
            return (TransactionResult)resultCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error executing transfer script for transaction {TransactionId}", transactionId);
            throw;
        }
    }

    public async Task<decimal> GetBalanceAsync(string accountId)
    {
        try
        {
            var key = $"account:{accountId}";
            var value = await _database.StringGetAsync(key);
            
            if (!value.HasValue)
            {
                return 0;
            }

            // Balance is stored as integer (cents), convert back to decimal
            var cents = (long)value;
            return cents / 100m;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting balance for account {AccountId}", accountId);
            throw;
        }
    }

    public async Task SetBalanceAsync(string accountId, decimal balance)
    {
        try
        {
            var key = $"account:{accountId}";
            // Store as integer (cents) for precision
            var cents = (long)(balance * 100);
            await _database.StringSetAsync(key, cents);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error setting balance for account {AccountId}", accountId);
            throw;
        }
    }

    private static string GetEmbeddedScript()
    {
        return @"local srcKey = KEYS[1]
local destKey = KEYS[2]
local idempotencyKey = KEYS[3]
local amount = tonumber(ARGV[1])
local expirySeconds = tonumber(ARGV[2])
if amount == nil or amount <= 0 then
    return -3
end
if redis.call(""EXISTS"", idempotencyKey) == 1 then
    return -1
end
local currentBalanceCents = tonumber(redis.call(""GET"", srcKey) or ""0"")
local amountCents = math.floor(amount * 100)
if currentBalanceCents < amountCents then
    return -2
end
redis.call(""DECRBY"", srcKey, amountCents)
redis.call(""INCRBY"", destKey, amountCents)
redis.call(""SET"", idempotencyKey, ""PROCESSED"", ""EX"", expirySeconds)
return 0";
    }
}

