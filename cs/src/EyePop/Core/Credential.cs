namespace EyePop.Core;

/// <summary>What the core knows of the token the shell holds. The token itself never enters the core.</summary>
internal sealed record Credential
{
    /// <summary>When the token the shell holds expires, known from <see cref="Input.Exchanged"/>.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>A failure demanded a new token and none has arrived yet, so every connect exchanges, whatever the attempts in between.</summary>
    public bool ExchangeOwed { get; init; }

    public bool MustExchange(DateTimeOffset now, TimeSpan margin) =>
        ExchangeOwed || ExpiresAt is not { } expires || expires - now < margin;

    public Credential Exchanged(DateTimeOffset expiresAt) => new() { ExpiresAt = expiresAt };

    public Credential Owed() => this with { ExchangeOwed = true };
}
