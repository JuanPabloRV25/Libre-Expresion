using Portal.Application.Commercial.Trafico;

namespace Portal.UnitTests;

public sealed class TraficoExecutiveTests
{
    [Theory]
    [InlineData("REVISE CODIGO")]
    [InlineData(" revise   código ")]
    [InlineData("0")]
    [InlineData("#N/A")]
    [InlineData("Ver partidas")]
    public void Placeholder_does_not_hide_a_valid_lower_source(string placeholder)
    {
        Assert.Equal("Asesora ficticia", TraficoExecutive.Resolve(
            [[new() { Executive = placeholder }], [new() { Executive = "Asesora ficticia" }]],
            new Dictionary<string, string>(), new Dictionary<string, string>()));
    }

    [Fact]
    public void Code_prefers_registered_user_then_catalog_and_preserves_leading_zeroes()
    {
        var row = new TraficoSourceRow { AdvisorCode = " 01 ", Executive = "REVISE CODIGO" };
        var catalog = new Dictionary<string, string> { ["01"] = "Vendedora ficticia", ["1"] = "Otra ficticia" };
        Assert.Equal("Vendedora ficticia", TraficoExecutive.Resolve([[row]], new Dictionary<string, string>(), catalog));
        Assert.Equal("Usuario ficticio", TraficoExecutive.Resolve([[row]], new Dictionary<string, string> { ["01"] = "Usuario ficticio" }, catalog));
        Assert.Equal("", TraficoExecutive.Resolve([[row with { AdvisorCode = "99" }]], new Dictionary<string, string>(), catalog));
    }

    [Fact]
    public void Conflicting_names_are_empty_and_legacy_original_code_is_supported()
    {
        var catalog = new Dictionary<string, string> { ["2"] = "Empresa ficticia SAS" };
        var row = new TraficoSourceRow { Original = new() { ["CODVENDEDOR"] = "2" }, Executive = "REVISE CODIGO" };
        Assert.Equal("Empresa ficticia SAS", TraficoExecutive.Resolve([[row]], new Dictionary<string, string>(), catalog));
        Assert.Equal("", TraficoExecutive.Resolve([[row, new() { Executive = "Otra ficticia" }]], new Dictionary<string, string>(), catalog));
    }
}
