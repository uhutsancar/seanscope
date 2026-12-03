using Shouldly;
using Terminal.Hosting;
using Xunit;

namespace Terminal.UnitTests;

public sealed class ApiRoleTests
{
    [Theory]
    [InlineData(null, ApiRoles.All)]
    [InlineData("", ApiRoles.All)]
    [InlineData("http,live,background", ApiRoles.All)]
    [InlineData("http, background", ApiRoles.Http | ApiRoles.Background)]
    [InlineData("LIVE", ApiRoles.Live)]
    public void Role_names_parse_to_roles(string? value, ApiRoles expected)
    {
        var (roles, unknown) = ApiRoleSetup.Parse(value);

        roles.ShouldBe(expected);
        unknown.ShouldBeEmpty();
    }

    [Fact]
    public void An_unknown_role_name_is_reported()
    {
        ApiRoleSetup.Parse("http,websockets").Unknown.ShouldBe(["websockets"]);
    }
}
