using System.Net;
using Microsoft.EntityFrameworkCore;
using Vodown.Repository;
using Vodown.Service.Entitlements;
using System.Text;
using System.Text.Json;
using Stripe;
using Vodown.Repository.Billing;
using Vodown.Service.Billing;
using Vodown.Service.Subscriptions;
using Xunit;

namespace Vodown.Tests;

[Collection("PostgreSQL")]
public sealed class RecurringPaymentTests
{
    [Theory]
    [InlineData("paid", SubscriptionStatus.Active)]
    [InlineData("refunded", SubscriptionStatus.Inactive)]
    [InlineData("partial-refund", SubscriptionStatus.Inactive)]
    [InlineData("disputed", SubscriptionStatus.Inactive)]
    [InlineData("dispute-won", SubscriptionStatus.Active)]
    [InlineData("unpaid", SubscriptionStatus.Inactive)]
    [InlineData("missing-payment", SubscriptionStatus.Inactive)]
    public async Task CurrentInvoiceControlsAccessWithoutAllowingDuplicateSubscription(string scenario,SubscriptionStatus expected)
    {
        var user = new Vodown.Shared.Domain.UserId(Guid.NewGuid());
        using var http = new HttpClient(new BillingHandler(scenario,user.Value.ToString()));
        var settings = new StripeSettings { SecretKey="sk_test_fixture", WebhookSecret="whsec_fixture",
            MonthlyPriceId="price_monthly", AnnualPriceId="price_annual", LifetimePriceId="price_lifetime" };
        var client = new StripeClient(settings.SecretKey,httpClient:new SystemNetHttpClient(http,maxNetworkRetries:0));
        var gateway = new StripeGateway(settings,new(()=>client));
        var state = await gateway.GetStateAsync(new BillingCustomer(user,"cus_fixture"),default);
        Assert.NotNull(state.Subscription);
        Assert.Equal(expected,state.Subscription.Status);
        Assert.True(state.Subscription.BlocksNewCheckout);
        Assert.Equal("monthly",state.Subscription.Interval);
        Assert.Equal("active",state.Subscription.ProviderStatus);
    }

    [Fact]
    public async Task PortalCancellationWithCancelAtIsShownAndLimitsAccess()
    {
        var user = new Vodown.Shared.Domain.UserId(Guid.NewGuid());
        using var http = new HttpClient(new BillingHandler("cancel-at",user.Value.ToString()));
        var settings = new StripeSettings { SecretKey="sk_test_fixture", WebhookSecret="whsec_fixture",
            MonthlyPriceId="price_monthly", AnnualPriceId="price_annual", LifetimePriceId="price_lifetime" };
        var client = new StripeClient(settings.SecretKey,httpClient:new SystemNetHttpClient(http,maxNetworkRetries:0));
        var gateway = new StripeGateway(settings,new(()=>client));
        var state = await gateway.GetStateAsync(new BillingCustomer(user,"cus_fixture"),default);
        Assert.True(state.Subscription?.CancelAtPeriodEnd);
        Assert.InRange(state.Subscription!.PaidThrough,DateTimeOffset.UtcNow.AddDays(4),DateTimeOffset.UtcNow.AddDays(6));
    }

    [PostgresFact]
    public async Task ReconciliationPersistsRefundAndRecoveryInPostgres()
    {
        var user = new Vodown.Shared.Domain.UserId(Guid.NewGuid());
        using var handler = new BillingHandler("paid",user.Value.ToString());
        using var http = new HttpClient(handler);
        var settings = new StripeSettings { SecretKey="sk_test_fixture", WebhookSecret="whsec_fixture",
            MonthlyPriceId="price_monthly", AnnualPriceId="price_annual", LifetimePriceId="price_lifetime" };
        var client = new StripeClient(settings.SecretKey,httpClient:new SystemNetHttpClient(http,maxNetworkRetries:0));
        var gateway = new StripeGateway(settings,new(()=>client));
        await using var db = new VodownDbContext(new DbContextOptionsBuilder<VodownDbContext>()
            .UseNpgsql(Environment.GetEnvironmentVariable("VODOWN_TEST_DATABASE"),n=>n.MigrationsHistoryTable("__EFMigrationsHistory","vodown")).Options);
        await db.Database.MigrateAsync();
        var repository = new BillingRepository(db);
        var service = new Vodown.Service.Billing.BillingService(repository,gateway,TimeProvider.System);
        var access = new EntitlementService(new SubscriptionRepository(db),TimeProvider.System);
        try
        {
            await repository.WithUserLockAsync(user,ct=>{repository.AddCustomer(new(user,"cus_fixture"));return Task.FromResult(true);},default);
            Assert.Contains(user,await db.BillingCustomers.OrderBy(x=>x.UserId).Take(100).Select(x=>x.UserId).ToListAsync());
            var summary = await service.SummaryAsync(user,default);
            Assert.True(summary.HasCustomer);
            Assert.Equal("pro",(await access.GetAsync(user,default)).Plan);
            handler.Scenario="refunded";
            await service.ReconcileAsync(user,default);
            Assert.Equal("free",(await access.GetAsync(user,default)).Plan);
            handler.Scenario="dispute-won";
            await service.ReconcileAsync(user,default);
            Assert.Equal("pro",(await access.GetAsync(user,default)).Plan);
        }
        finally
        {
            await db.Subscriptions.Where(x=>x.UserId==user).ExecuteDeleteAsync();
            await db.BillingCustomers.Where(x=>x.UserId==user).ExecuteDeleteAsync();
        }
    }

    private sealed class BillingHandler(string scenario,string user) : HttpMessageHandler
    {
        public string Scenario { get; set; } = scenario;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            var scenario=Scenario;
            var path=request.RequestUri!.AbsolutePath;
            object body=path switch
            {
                "/v1/subscriptions" => new { @object="list",has_more=false,data=new[]{new {id="sub_fixture",@object="subscription",customer="cus_fixture",livemode=false,status="active",latest_invoice="in_fixture",cancel_at_period_end=false,cancel_at=scenario=="cancel-at" ? DateTimeOffset.UtcNow.AddDays(5).ToUnixTimeSeconds() : (long?)null,metadata=new {vodown_user_id=user},items=new {data=new[]{new{id="si_fixture",@object="subscription_item",quantity=1,current_period_end=DateTimeOffset.UtcNow.AddDays(10).ToUnixTimeSeconds(),price=new{id="price_monthly",@object="price"}}}}}}},
                "/v1/checkout/sessions" => new {@object="list",has_more=false,data=Array.Empty<object>()},
                "/v1/invoices/in_fixture" => new {id="in_fixture",@object="invoice",livemode=false,customer="cus_fixture",status=scenario=="unpaid"?"open":"paid",amount_paid=500},
                "/v1/invoice_payments" => new {@object="list",has_more=false,data=scenario=="missing-payment"?Array.Empty<object>():new object[]{new {id="inpay_fixture",@object="invoice_payment",status="paid",payment=new {type="payment_intent",payment_intent="pi_fixture"}}}},
                "/v1/payment_intents/pi_fixture" => new {id="pi_fixture",@object="payment_intent",customer="cus_fixture",livemode=false,status="succeeded",latest_charge=new{id="ch_fixture",@object="charge",customer="cus_fixture",livemode=false,paid=true,amount_refunded=scenario=="refunded"?500:scenario=="partial-refund"?100:0,disputed=scenario is "disputed" or "dispute-won"}},
                "/v1/disputes" => new {@object="list",has_more=false,data=new[]{new{id="dp_fixture",@object="dispute",status=scenario=="dispute-won"?"won":"needs_response"}}},
                _ => throw new InvalidOperationException($"Unexpected Stripe request {path}")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json") });
        }
    }
}
