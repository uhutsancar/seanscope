using Microsoft.Extensions.Configuration;
using Shouldly;
using Terminal.Hosting;
using Xunit;

namespace Terminal.UnitTests;

public sealed class DotEnvFileTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("dotenv-tests-");

    public void Dispose() => root.Delete(recursive: true);

    [Fact]
    public void Parse_skips_comments_and_blank_lines_and_keeps_equals_inside_values()
    {
        var values = DotEnvFile.Parse(
        [
            "# comment",
            "",
            "Database__ConnectionString=Host=localhost;Port=5432;Database=x",
            "  SPACED_KEY  =  spaced value  ",
        ]).ToDictionary();

        values.Count.ShouldBe(2);
        values["Database__ConnectionString"].ShouldBe("Host=localhost;Port=5432;Database=x");
        values["SPACED_KEY"].ShouldBe("spaced value");
    }

    [Theory]
    [InlineData("KEY=\"quoted # value\"", "quoted # value")]
    [InlineData("KEY='single $value'", "single $value")]
    [InlineData("KEY=\"unbalanced'", "\"unbalanced'")]
    [InlineData("KEY=", "")]
    public void Parse_strips_matching_quotes_only(string line, string expected) =>
        DotEnvFile.Parse([line]).Single().Value.ShouldBe(expected);

    [Fact]
    public void Parse_rejects_malformed_line_without_echoing_its_content()
    {
        var content = $"not-a-pair-{Guid.NewGuid():N}";

        var exception = Should.Throw<FormatException>(() => DotEnvFile.Parse(["A=1", content]).ToList());

        exception.Message.ShouldContain("line 2");
        exception.Message.ShouldNotContain(content);
    }

    [Fact]
    public void FindUpwards_returns_the_nearest_file_in_a_parent_directory()
    {
        var nested = root.CreateSubdirectory("src").CreateSubdirectory("Terminal.Api");
        File.WriteAllText(Path.Combine(root.FullName, DotEnvFile.FileName), "A=1");

        DotEnvFile.FindUpwards(nested.FullName).ShouldBe(Path.Combine(root.FullName, DotEnvFile.FileName));
    }

    [Fact]
    public void AddDotEnvFile_maps_double_underscores_and_never_loads_worker_only_keys()
    {
        File.WriteAllLines(Path.Combine(root.FullName, DotEnvFile.FileName),
        [
            "Database__ConnectionString=Host=db",
            "Alpaca__KeyId=fake-key-id",
            "Alpaca__SecretKey=fake-secret",
            "Apinoktam__ApiKey=fake-api-key",
        ]);

        var configuration = new ConfigurationBuilder()
            .AddDotEnvFile(root.FullName, DotEnvFile.WorkerOnlyKeyPrefixes)
            .Build();

        configuration["Database:ConnectionString"].ShouldBe("Host=db");
        configuration.GetSection("Alpaca").Exists().ShouldBeFalse();
        configuration.GetSection("Apinoktam").Exists().ShouldBeFalse();
    }

    [Fact]
    public void AddDotEnvFile_lets_real_environment_variables_win()
    {
        var section = $"DotEnvTest{Guid.NewGuid():N}";
        File.WriteAllText(Path.Combine(root.FullName, DotEnvFile.FileName), $"{section}__Value=from-file");
        Environment.SetEnvironmentVariable($"{section}__Value", "from-environment");
        try
        {
            var configuration = new ConfigurationBuilder()
                .AddEnvironmentVariables()
                .AddDotEnvFile(root.FullName, [])
                .Build();

            configuration[$"{section}:Value"].ShouldBe("from-environment");
        }
        finally
        {
            Environment.SetEnvironmentVariable($"{section}__Value", null);
        }
    }
}
