namespace ZoomCheck.Relay.Contracts;

// A null id opens a fresh share. Updates must reference that exact generation.
public sealed record ShareWrite(string? Id, string Nonce, string Ciphertext, DateTimeOffset CapturedAt);
public sealed record ShareReceipt(string Id, string? Reader, int RemainingMs);
public sealed record ShareView(string Nonce, string Ciphertext, int RemainingMs);
