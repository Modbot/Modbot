using System.Text;

namespace Modbot.Backups.Tools;

/// <summary>A new recovery key: the public half Modbot keeps, the private half shown once.</summary>
public sealed record RecoveryKeyPair(string PublicKey, string PrivateKey);

/// <summary>What checking a pasted recovery key found.</summary>
public enum RecoveryKeyCheck
{
    /// <summary>It opens the newest backup.</summary>
    Opens,

    /// <summary>It is a recovery key, but not the one the backups are locked to.</summary>
    WrongKey,

    /// <summary>It is not a recovery key at all.</summary>
    NotAKey,
}

/// <summary>
/// Makes and checks recovery keys with <c>age-keygen</c> and <c>age</c>.
/// </summary>
/// <remarks>
/// <para>
/// <strong>The private half never touches the disk and is never logged.</strong> It is read from
/// <c>age-keygen</c>'s standard output into memory, handed back once, and a pasted one goes to
/// <c>age</c> on its standard input. Nothing here writes it to a file, a log line, a column or an
/// exception message.
/// </para>
/// <para>
/// age is used rather than file encryption of Modbot's own, because getting that right is a project
/// of its own and age already is one: small, audited, and the same tool the operator uses to open a
/// backup by hand.
/// </para>
/// </remarks>
public sealed class RecoveryKeys
{
    /// <summary>The start of every age private key.</summary>
    public const string PrivatePrefix = "AGE-SECRET-KEY-1";

    /// <summary>The start of every age public key.</summary>
    public const string PublicPrefix = "age1";

    /// <summary>
    /// The first bytes of every pg_dump custom-format file. A key that turns the start of a backup
    /// into these has opened it.
    /// </summary>
    internal static readonly byte[] DumpMagic = "PGDMP"u8.ToArray();

    private readonly BackupTools _tools;

    public RecoveryKeys(BackupTools tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        _tools = tools;
    }

    /// <summary>Makes a new key pair, or says in one sentence why it could not.</summary>
    public async Task<(RecoveryKeyPair? Pair, string? Problem)> MakeAsync(CancellationToken ct)
    {
        if (_tools.Find(BackupTools.AgeKeygen) is not { } keygen)
            return (null, "age-keygen is not installed on this server.");

        var result = await _tools.RunAsync(new ToolCall(keygen, []), ct).ConfigureAwait(false);

        if (!result.Ok)
            return (null, "age-keygen failed: " + result.Problem);

        return ReadPair(result.Output) is { } pair
            ? (pair, null)
            : (null, "age-keygen did not give a key.");
    }

    /// <summary>The public half of a private key, or null when it is not one.</summary>
    public async Task<string?> PublicKeyOfAsync(string privateKey, CancellationToken ct)
    {
        if (!LooksLikePrivateKey(privateKey) || _tools.Find(BackupTools.AgeKeygen) is not { } keygen)
            return null;

        var result = await _tools.RunAsync(
            new ToolCall(keygen, ["-y"], WriteInput: (stdin, token) => WriteKeyAsync(stdin, privateKey, token)),
            ct).ConfigureAwait(false);

        var line = result.Output.Trim();
        return result.Ok && line.StartsWith(PublicPrefix, StringComparison.Ordinal) ? line : null;
    }

    /// <summary>
    /// Whether a pasted key opens a locked backup: <c>age</c> decrypts the start of the file and the
    /// start must be a pg_dump file.
    /// </summary>
    /// <param name="lockedFile">
    /// The locked backup, or only its first part: age writes out each 64 KB piece as it checks it,
    /// so the first piece is enough to know.
    /// </param>
    public async Task<bool> OpensAsync(string privateKey, string lockedFile, CancellationToken ct)
    {
        if (!LooksLikePrivateKey(privateKey) || _tools.Find(BackupTools.Age) is not { } age)
            return false;

        var start = new byte[DumpMagic.Length];
        var read = 0;

        await _tools.RunAsync(
            new ToolCall(
                age,
                ["--decrypt", "--identity", "-", lockedFile],
                WriteInput: (stdin, token) => WriteKeyAsync(stdin, privateKey, token),
                ReadOutput: async (stdout, token) =>
                {
                    while (read < start.Length)
                    {
                        var n = await stdout.ReadAsync(start.AsMemory(read), token).ConfigureAwait(false);
                        if (n == 0)
                            break;
                        read += n;
                    }
                },
                StopAfterRead: true),
            ct).ConfigureAwait(false);

        return read == start.Length && start.AsSpan().SequenceEqual(DumpMagic);
    }

    /// <summary>
    /// Checks a pasted key against the stored public half and the newest backup.
    /// </summary>
    public async Task<RecoveryKeyCheck> CheckAsync(
        string privateKey, string storedPublicKey, string? newestLockedFile, CancellationToken ct)
    {
        var key = Clean(privateKey);

        if (await PublicKeyOfAsync(key, ct).ConfigureAwait(false) is not { } publicKey)
            return RecoveryKeyCheck.NotAKey;

        if (!string.Equals(publicKey, storedPublicKey, StringComparison.Ordinal))
            return RecoveryKeyCheck.WrongKey;

        if (newestLockedFile is null)
            return RecoveryKeyCheck.Opens;

        return await OpensAsync(key, newestLockedFile, ct).ConfigureAwait(false)
            ? RecoveryKeyCheck.Opens
            : RecoveryKeyCheck.WrongKey;
    }

    /// <summary>
    /// The pair in <c>age-keygen</c>'s output: a <c># public key:</c> comment line and the
    /// private key line.
    /// </summary>
    internal static RecoveryKeyPair? ReadPair(string output)
    {
        string? publicKey = null;
        string? privateKey = null;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();

            if (line.StartsWith("# public key:", StringComparison.OrdinalIgnoreCase))
                publicKey = line["# public key:".Length..].Trim();
            else if (line.StartsWith(PrivatePrefix, StringComparison.Ordinal))
                privateKey = line;
        }

        return publicKey is not null && publicKey.StartsWith(PublicPrefix, StringComparison.Ordinal) && privateKey is not null
            ? new RecoveryKeyPair(publicKey, privateKey)
            : null;
    }

    /// <summary>The key line out of whatever was pasted: the whole downloaded file, or just the key.</summary>
    internal static string Clean(string pasted)
    {
        if (string.IsNullOrWhiteSpace(pasted))
            return string.Empty;

        var line = pasted.Split('\n')
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.StartsWith(PrivatePrefix, StringComparison.OrdinalIgnoreCase));

        return (line ?? pasted.Trim()).ToUpperInvariant();
    }

    internal static bool LooksLikePrivateKey(string key)
        => key.StartsWith(PrivatePrefix, StringComparison.Ordinal) && key.Length < 200 && !key.Contains('\n');

    private static async Task WriteKeyAsync(Stream stdin, string key, CancellationToken ct)
    {
        var bytes = Encoding.ASCII.GetBytes(key + "\n");
        await stdin.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stdin.FlushAsync(ct).ConfigureAwait(false);
    }
}
