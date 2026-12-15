using Microsoft.Extensions.Logging.Abstractions;
using Modbot.Backups.Tools;

namespace Modbot.Backups.Tests;

public sealed class BackupToolsTests
{
    [Fact]
    public void The_keyword_form_compose_uses_becomes_the_postgres_environment()
    {
        var environment = BackupTools.EnvironmentFor(
            "Host=postgres;Port=5432;Database=modbot;Username=modbot;Password=p@ss:w/rd");

        Assert.Equal("postgres", environment["PGHOST"]);
        Assert.Equal("5432", environment["PGPORT"]);
        Assert.Equal("modbot", environment["PGDATABASE"]);
        Assert.Equal("modbot", environment["PGUSER"]);
        Assert.Equal("p@ss:w/rd", environment["PGPASSWORD"]);
        Assert.Equal("prefer", environment["PGSSLMODE"]);
        Assert.Equal("modbot-backup", environment["PGAPPNAME"]);
    }

    [Fact]
    public void A_password_with_awkward_characters_arrives_as_it_is()
    {
        var environment = BackupTools.EnvironmentFor(
            "Host=db.example;Port=6543;Database=railway;Username=postgres;Password='a;b=c d@e:f/g'");

        Assert.Equal("a;b=c d@e:f/g", environment["PGPASSWORD"]);
        Assert.Equal("6543", environment["PGPORT"]);
        Assert.Equal("railway", environment["PGDATABASE"]);
    }

    [Theory]
    [InlineData("Disable", "disable")]
    [InlineData("Require", "require")]
    [InlineData("VerifyFull", "verify-full")]
    [InlineData("VerifyCA", "verify-ca")]
    [InlineData("Prefer", "prefer")]
    public void The_ssl_setting_carries_over(string npgsql, string libpq)
    {
        var environment = BackupTools.EnvironmentFor($"Host=h;Database=d;Username=u;Password=p;SSL Mode={npgsql}");

        Assert.Equal(libpq, environment["PGSSLMODE"]);
    }

    [Fact]
    public void Another_database_on_the_same_server_changes_only_the_database()
    {
        var environment = BackupTools.EnvironmentFor("Host=h;Database=modbot;Username=u;Password=p", "scratch");

        Assert.Equal("scratch", environment["PGDATABASE"]);
        Assert.Equal("h", environment["PGHOST"]);
        Assert.Equal("p", environment["PGPASSWORD"]);
    }

    [Fact]
    public void The_password_is_never_in_the_arguments_only_the_environment()
    {
        var environment = BackupTools.EnvironmentFor("Host=h;Database=d;Username=u;Password=secret-value");

        Assert.DoesNotContain(environment, e => e.Key != "PGPASSWORD" && e.Value.Contains("secret-value", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("pg_dump (PostgreSQL) 18.1 (Ubuntu 18.1-1.pgdg24.04+2)", 18)]
    [InlineData("pg_dump (PostgreSQL) 16.4", 16)]
    [InlineData("pg_restore (PostgreSQL) 9.6.24", 9)]
    [InlineData("something else", null)]
    [InlineData("", null)]
    public void The_major_version_is_read_from_the_version_line(string line, int? major)
        => Assert.Equal(major, BackupTools.MajorOf(line));

    [Fact]
    public void The_server_version_number_gives_its_major()
    {
        Assert.Equal(16, BackupTools.MajorOfServer(160004));
        Assert.Equal(18, BackupTools.MajorOfServer(180001));
    }

    [Fact]
    public void An_older_tool_than_the_server_is_one_sentence()
    {
        Assert.Null(BackupTools.VersionProblem(18, 16));
        Assert.Null(BackupTools.VersionProblem(16, 16));
        Assert.Contains("PostgreSQL 16", BackupTools.VersionProblem(16, 17));
        Assert.NotNull(BackupTools.VersionProblem(null, 16));
    }

    [Fact]
    public void The_problem_line_is_the_last_one_short_and_without_the_password()
    {
        var problem = BackupTools.ProblemOf(
            "pg_dump: warning: first\npg_dump: error: connection failed: password hunter2 rejected\n\n",
            "hunter2");

        Assert.Equal("connection failed: password *** rejected", problem);
        Assert.True(BackupTools.ProblemOf(new string('x', 2000), null).Length <= 301);
    }

    [Fact]
    public void Ages_request_for_bug_reports_is_not_taken_for_the_problem()
    {
        var problem = BackupTools.ProblemOf(
            "age: error: malformed recipient \"age1broken\": invalid bech32\nage: report unexpected or unhelpful errors at https://filippo.io/age/report\n",
            null);

        Assert.StartsWith("malformed recipient", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void The_newest_postgres_version_folder_is_found_before_the_path()
    {
        if (OperatingSystem.IsWindows())
            return;

        var files = new HashSet<string>
        {
            "/usr/lib/postgresql/16/bin/pg_dump",
            "/usr/lib/postgresql/18/bin/pg_dump",
            "/usr/bin/pg_dump",
            "/usr/bin/age",
        };

        var tools = new BackupTools(
            NullLogger<BackupTools>.Instance,
            name => name == "PATH" ? "/usr/local/bin:/usr/bin" : null,
            files.Contains,
            root => root == "/usr/lib/postgresql" ? ["/usr/lib/postgresql/16", "/usr/lib/postgresql/18", "/usr/lib/postgresql/common"] : []);

        Assert.Equal("/usr/lib/postgresql/18/bin/pg_dump", tools.Find(BackupTools.PgDump));
        Assert.Equal("/usr/bin/age", tools.Find(BackupTools.Age));
        Assert.Null(tools.Find(BackupTools.PgRestore));
    }
}
