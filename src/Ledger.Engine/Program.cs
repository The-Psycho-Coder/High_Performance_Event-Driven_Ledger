using Ledger.Engine.Infrastructure;
using Ledger.Engine.Services;
using StackExchange.Redis;
using System.Reflection;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container
builder.Services.AddGrpc(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.MaxReceiveMessageSize = 4 * 1024 * 1024; // 4 MB
    options.MaxSendMessageSize = 4 * 1024 * 1024; // 4 MB
});

// Configure Redis
var redisConnectionString = builder.Configuration["Redis:ConnectionString"] ?? "localhost:6379";
builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
{
    var logger = sp.GetRequiredService<ILogger<Program>>();
    logger.LogInformation("Connecting to Redis at {ConnectionString}", redisConnectionString);
    
    return ConnectionMultiplexer.Connect(redisConnectionString, options =>
    {
        options.AbortOnConnectFail = false;
        options.ConnectRetry = 3;
        options.ConnectTimeout = 5000;
    });
});

// Register repositories and services
builder.Services.AddScoped<IRedisRepository, RedisRepository>();
builder.Services.AddSingleton<IKafkaProducer, KafkaProducer>();

// Configure logging
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();

var app = builder.Build();

// Configure the HTTP request pipeline
app.MapGrpcService<LedgerService>();

// Health check endpoint
app.MapGet("/health", () => Results.Ok(new { status = "healthy", timestamp = DateTime.UtcNow }));

// Info endpoint
app.MapGet("/", () => Results.Ok(new
{
    service = "Ledger Engine",
    version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0",
    description = "High-performance event-driven ledger system - Hot Path (Write)",
    endpoints = new
    {
        grpc = "gRPC service available on configured port",
        health = "/health"
    }
}));

app.Logger.LogInformation("Ledger Engine starting...");
app.Logger.LogInformation("Redis: {RedisConnection}", redisConnectionString);
app.Logger.LogInformation("Kafka: {KafkaBootstrap}", builder.Configuration["Kafka:BootstrapServers"] ?? "localhost:9092");

app.Run();

