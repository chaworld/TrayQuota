using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace TrayQuota.Core.Models;

public sealed record Account(
    Guid Id,
    ProviderKind Kind,
    string Label,
    string? Organization = null,
    string? Domain = null,
    DateTimeOffset AddedAt = default)
{
    /// "{kind}@{first 8 hex of id}", the key used everywhere (snapshots, layout, CLI).
    [JsonIgnore]
    public string CardId => $"{Kind.Id()}@{Id.ToString("N")[..8]}";

    [JsonIgnore]
    public AuthMethod AuthMethod => Organization != null ? AuthMethod.OrganizationToken : Kind.DefaultAuth();

    /// "Claude · Work", or just "Claude" when the label is empty or equals the provider name.
    [JsonIgnore]
    public string FullName =>
        string.IsNullOrWhiteSpace(Label) || string.Equals(Label, Kind.DisplayName(), StringComparison.OrdinalIgnoreCase)
            ? Kind.DisplayName()
            : $"{Kind.DisplayName()} · {Label}";

    [JsonIgnore]
    public string AccountName => string.IsNullOrWhiteSpace(Label) ? Kind.DisplayName() : Label;

    public static Account Create(ProviderKind kind, string label, string? organization = null, string? domain = null) =>
        new(Guid.NewGuid(), kind, label, organization, domain, DateTimeOffset.UtcNow);
}

public sealed record OAuthTokens(
    string AccessToken,
    string? RefreshToken = null,
    DateTimeOffset? ExpiresAt = null,
    Dictionary<string, string>? Extras = null)
{
    public const string IdentityKey = "account_identity";
    public static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);

    public string? Extra(string key) => Extras != null && Extras.TryGetValue(key, out var v) ? v : null;

    public OAuthTokens WithExtra(string key, string value)
    {
        var copy = Extras == null ? new Dictionary<string, string>() : new Dictionary<string, string>(Extras);
        copy[key] = value;
        return this with { Extras = copy };
    }

    public bool NeedsRefresh(DateTimeOffset now) =>
        RefreshToken != null && ExpiresAt is { } exp && exp <= now + RefreshMargin;
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(OAuthCredential), "oauth")]
[JsonDerivedType(typeof(ApiKeyCredential), "apiKey")]
public abstract record AccountCredential
{
    /// Identifies the login, so the same sign-in or key isn't added twice.
    [JsonIgnore]
    public abstract string? Identity { get; }
}

public sealed record OAuthCredential(OAuthTokens Tokens) : AccountCredential
{
    [JsonIgnore]
    public override string? Identity => Tokens.Extra(OAuthTokens.IdentityKey);
}

public sealed record ApiKeyCredential(string Key) : AccountCredential
{
    [JsonIgnore]
    public override string? Identity =>
        "key:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key))).ToLowerInvariant();
}
