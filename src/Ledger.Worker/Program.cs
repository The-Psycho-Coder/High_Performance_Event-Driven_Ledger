using Ledger.Persistence;
using Ledger.Worker.Consumers;

var builder = Host.CreateApplicationBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is required.");
builder.Services.AddSingleton<ILedgerStore>(_ => new SqlLedgerStore(connectionString));
builder.Services.AddHostedService<ReconciliationWorker>();

var host = builder.Build();
await host.Services.GetRequiredService<ILedgerStore>().InitializeAsync();
await host.RunAsync();
