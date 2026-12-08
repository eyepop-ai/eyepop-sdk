namespace EyePop.Core;

internal sealed record Credential
{
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>A failure demanded a new token, so every connect exchanges until one arrives.</summary>
    public bool ExchangeOwed { get; init; }

    public bool MustExchange(DateTimeOffset now, TimeSpan margin) =>
        ExchangeOwed || ExpiresAt is not { } expires || expires - now < margin;

    public Credential Exchanged(DateTimeOffset expiresAt) => new() { ExpiresAt = expiresAt };

    public Credential Owed() => this with { ExchangeOwed = true };
}
