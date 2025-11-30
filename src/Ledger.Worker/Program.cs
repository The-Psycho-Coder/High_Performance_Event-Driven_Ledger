using Ledger.Worker.Consumers;
using Ledger.Worker.Data;

var builder = Host.CreateApplicationBuilder(args);

// Configure logging
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();

// Register services
builder.Services.AddSingleton<ILedgerDbContext, LedgerDbContext>();
builder.Services.AddHostedService<ReconciliationWorker>();

// Validate configuration
var kafkaBootstrap = builder.Configuration["Kafka:BootstrapServers"] ?? "localhost:9092";
var sqlConnection = builder.Configuration.GetConnectionString("DefaultConnection");

if (string.IsNullOrEmpty(sqlConnection))
{
    throw new InvalidOperationException(
        "DefaultConnection string is required. " +
        "Set it in appsettings.json or environment variable ConnectionStrings:DefaultConnection");
}

var logger = builder.Services.BuildServiceProvider().GetRequiredService<ILogger<Program>>();
logger.LogInformation("Ledger Worker starting...");
logger.LogInformation("Kafka Bootstrap Servers: {KafkaBootstrap}", kafkaBootstrap);
logger.LogInformation("SQL Server Connection: {SqlServer}", 
    sqlConnection.Replace("Password=YourStrong!Password123", "Password=***"));

var host = builder.Build();
host.Run();

