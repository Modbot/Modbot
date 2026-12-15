using Microsoft.Extensions.Logging.Abstractions;
using Modbot.Backups.Tools;

namespace Modbot.Backups.Tests;

public sealed class RecoveryKeysTests
{
    private const string KeygenOutput =
        "# created: 2026-12-15T20:00:00Z\n"
        + "# public key: age1ql3z7hjy54pw3hyww5ayyfg7zqgvc7w3j2elw8zmrj2kg5sfn9aqmcac8p\n"
        + "AGE-SECRET-KEY-1GFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPQ4EGAEX\n";

    [Fact]
    public void The_pair_is_read_from_age_keygen_output()
    {
        var pair = RecoveryKeys.ReadPair(KeygenOutput);

        Assert.NotNull(pair);
        Assert.Equal("age1ql3z7hjy54pw3hyww5ayyfg7zqgvc7w3j2elw8zmrj2kg5sfn9aqmcac8p", pair.PublicKey);
        Assert.StartsWith("AGE-SECRET-KEY-1", pair.PrivateKey, StringComparison.Ordinal);
    }

    [Fact]
    public void Output_without_a_key_is_no_pair()
    {
        Assert.Null(RecoveryKeys.ReadPair("# public key: age1abc\n"));
        Assert.Null(RecoveryKeys.ReadPair(""));
    }

    [Fact]
    public void A_pasted_downloaded_file_is_cut_down_to_the_key_line()
    {
        Assert.Equal(
            "AGE-SECRET-KEY-1GFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPYYSJZGFPQ4EGAEX",
            RecoveryKeys.Clean(KeygenOutput));

        Assert.Equal("AGE-SECRET-KEY-1ABC", RecoveryKeys.Clean("  age-secret-key-1abc \r\n"));
    }

    [Fact]
    public void Only_a_single_age_private_key_line_is_used()
    {
        Assert.True(RecoveryKeys.LooksLikePrivateKey("AGE-SECRET-KEY-1ABC"));
        Assert.False(RecoveryKeys.LooksLikePrivateKey("age1abc"));
        Assert.False(RecoveryKeys.LooksLikePrivateKey("AGE-SECRET-KEY-1A\nAGE-SECRET-KEY-1B"));
    }

    /// <summary>Against the real age-keygen and age, where they are installed (the image has both).</summary>
    [Fact]
    public async Task A_made_key_opens_what_is_locked_to_it_and_another_key_does_not()
    {
        var ct = TestContext.Current.CancellationToken;
        var tools = new BackupTools(NullLogger<BackupTools>.Instance);

        Assert.SkipWhen(tools.Find(BackupTools.Age) is null || tools.Find(BackupTools.AgeKeygen) is null, "age is not installed here.");

        var keys = new RecoveryKeys(tools);
        var (pair, problem) = await keys.MakeAsync(ct);
        var (other, _) = await keys.MakeAsync(ct);

        Assert.Null(problem);
        Assert.NotNull(pair);
        Assert.NotNull(other);
        Assert.Equal(pair.PublicKey, await keys.PublicKeyOfAsync(pair.PrivateKey, ct));

        var folder = Directory.CreateTempSubdirectory("modbot-key-test").FullName;

        try
        {
            var plain = Path.Combine(folder, "plain");
            var locked = Path.Combine(folder, "locked.age");
            await File.WriteAllBytesAsync(plain, [.. "PGDMP"u8, .. new byte[100_000]], ct);

            var result = await tools.RunAsync(
                new ToolCall(tools.Find(BackupTools.Age)!, ["--encrypt", "--recipient", pair.PublicKey, "--output", locked, plain]),
                ct);
            Assert.True(result.Ok, result.Problem);

            Assert.Equal(RecoveryKeyCheck.Opens, await keys.CheckAsync(pair.PrivateKey, pair.PublicKey, locked, ct));
            Assert.Equal(RecoveryKeyCheck.WrongKey, await keys.CheckAsync(other.PrivateKey, pair.PublicKey, locked, ct));
            Assert.Equal(RecoveryKeyCheck.NotAKey, await keys.CheckAsync("not a key", pair.PublicKey, locked, ct));
            Assert.Equal(RecoveryKeyCheck.Opens, await keys.CheckAsync(pair.PrivateKey, pair.PublicKey, null, ct));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
