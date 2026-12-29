using Microsoft.EntityFrameworkCore;
using Vodown.Repository;
using Vodown.Service.Billing;

namespace Vodown.API;

public sealed class BillingReconciliationWorker(
    IServiceScopeFactory scopes,
    IConfiguration configuration,
    ILogger<BillingReconciliationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Billing:ReconciliationEnabled", true)) return;
        var minutes = Math.Clamp(configuration.GetValue("Billing:ReconciliationMinutes", 60), 5, 1440);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(minutes), stoppingToken);
                await ReconcileCustomers(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                logger.LogError("Billing reconciliation sweep failed ({ExceptionType})", exception.GetType().Name);
            }
        }
    }

    private async Task ReconcileCustomers(CancellationToken cancellationToken)
    {
        for (var offset = 0; ; offset += 100)
        {
            await using var batch = scopes.CreateAsyncScope();
            if (!batch.ServiceProvider.GetRequiredService<IBillingGateway>().IsConfigured) return;
            var db = batch.ServiceProvider.GetRequiredService<VodownDbContext>();
            var users = await db.BillingCustomers.AsNoTracking().OrderBy(x => x.UserId)
                .Skip(offset).Take(100).Select(x => x.UserId).ToListAsync(cancellationToken);
            foreach (var user in users)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(90));
                    await scope.ServiceProvider.GetRequiredService<BillingService>().ReconcileAsync(user, timeout.Token);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    logger.LogError("Billing customer reconciliation failed ({ExceptionType}); next sweep will retry", exception.GetType().Name);
                }
            }
            if (users.Count < 100) return;
        }
    }
}
