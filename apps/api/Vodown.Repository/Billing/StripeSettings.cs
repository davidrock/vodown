namespace Vodown.Repository.Billing;
public sealed class StripeSettings
{
    // Live must be selected explicitly; an omitted setting preserves the sandbox.
    public string Mode { get; set; } = "test";
    public bool IsLiveMode => string.Equals(Mode, "live", StringComparison.Ordinal);
    public bool HasValidModeAndKey => (Mode == "test" && SecretKey.StartsWith("sk_test_", StringComparison.Ordinal))
        || (Mode == "live" && SecretKey.StartsWith("sk_live_", StringComparison.Ordinal));
    public bool HasValidWebBaseUrl => Uri.TryCreate(WebBaseUrl, UriKind.Absolute, out var uri)
        && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
        && (uri.Scheme == Uri.UriSchemeHttps || (!IsLiveMode && uri.Scheme == Uri.UriSchemeHttp && uri.Host == "localhost"));
    public string SecretKey { get; set; } = "";
    public string WebhookSecret { get; set; } = "";
    public string MonthlyPriceId { get; set; } = "";
    public string AnnualPriceId { get; set; } = "";
    public string LifetimePriceId { get; set; } = "";
    public string WebBaseUrl { get; set; } = "http://localhost:3000";
    public string PortalConfigurationId { get; set; } = "";
}
