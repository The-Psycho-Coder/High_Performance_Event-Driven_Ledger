-- Atomic Transaction Script for Redis
-- This script ensures that balance checks and transfers happen atomically
-- No other Redis command can execute while this script runs, preventing race conditions

-- KEYS[1] = Source Account Key (e.g., "account:101")
-- KEYS[2] = Destination Account Key (e.g., "account:102")
-- KEYS[3] = Idempotency Key (e.g., "tx:uuid-5678")
-- ARGV[1] = Amount to Transfer (as string)
-- ARGV[2] = Expiry for Idempotency Key in seconds (e.g., "86400" for 24 hours)

local srcKey = KEYS[1]
local destKey = KEYS[2]
local idempotencyKey = KEYS[3]
local amount = tonumber(ARGV[1])
local expirySeconds = tonumber(ARGV[2])

-- Validate amount
if amount == nil or amount <= 0 then
    return -3  -- Invalid amount
end

-- 1. Idempotency Check (Has this transaction been processed before?)
if redis.call("EXISTS", idempotencyKey) == 1 then
    return -1  -- Code for "Duplicate Transaction"
end

-- 2. Balance Check (Optimistic Concurrency Control)
-- Get current balance, defaulting to 0 if account doesn't exist
-- Balance is stored as integer (cents) in Redis
local currentBalanceCents = tonumber(redis.call("GET", srcKey) or "0")
local amountCents = math.floor(amount * 100)

if currentBalanceCents < amountCents then
    return -2  -- Code for "Insufficient Funds"
end

-- 3. The Atomic Swap (Double Entry Bookkeeping)
-- Deduct from source account (amount in cents)
redis.call("DECRBY", srcKey, amountCents)

-- Add to destination account (amount in cents)
redis.call("INCRBY", destKey, amountCents)

-- 4. Set Idempotency Key (Lock this transaction ID to prevent duplicates)
redis.call("SET", idempotencyKey, "PROCESSED", "EX", expirySeconds)

-- 5. Return success code
return 0  -- Success

