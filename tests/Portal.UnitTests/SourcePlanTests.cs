using Portal.Application.Commercial.SalesControl;
using Portal.Application.Commercial.SalesDashboard;
using Portal.Application.Commercial.Trafico;

namespace Portal.UnitTests;

public sealed class SourcePlanTests
{
    private static readonly DateTimeOffset Cutoff = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
    private static ControlRow Order(string op, decimal? amount, string? issue = null) => new(Guid.NewGuid(), op, 1, "Planta", "", [new("2026-11", 90)],
        new(null, new("Cliente ficticio", "Caja de prueba", "", "Asesora ficticia", null, 10, 10, 100, null), [], [], 0, 100, 10, [], false)
        { ForecastCoverage = ["2026-11"], SourcePlans = [new("2026-10", amount, 100, new('a',64), "PLANTA", [6], issue)] }, Cutoff);
    private static DashboardResult Read(params ControlRow[] orders)
    {
        var id=Guid.NewGuid();
        return SalesDashboardEngine.Calculate(new("2026-10",1,[id],100,[],[],Cutoff),[new(id,"Informe ficticio",1,Cutoff)],
            [new(id,"Informe ficticio","1","FE01","101",new(2026,10,2),"Cliente ficticio","1","Línea prueba","Asesora ficticia",200,false)],
            orders,Cutoff,true,true,true);
    }
    [Fact]
    public void October_source_snapshot_does_not_add_november_allocations_against_the_same_balance()
    {
        var result=Read(Order("1",80));
        Assert.Equal(80m,result.Metrics.Forecast.Value);
        Assert.Equal(280m,result.Metrics.ClosureProjected);
        Assert.True(SalesDashboardEngine.SourcePlanBalancesCovered([Order("1",80)],"2026-10"));
    }
    [Fact]
    public void Missing_source_plan_keeps_a_partial_estimate_without_creating_a_zero_or_complete_closure()
    {
        var result=Read(Order("1",80),Order("2",null,"El original no informa previsión."));
        Assert.Null(result.Metrics.Forecast.Value); Assert.Equal(80m,result.Metrics.Forecast.KnownSubtotal);
        Assert.Null(result.Metrics.ClosureProjected); Assert.False(result.CanProject);
        Assert.Equal(280m,result.Metrics.ClosureEstimate!.KnownSubtotal); Assert.False(result.Metrics.ClosureEstimate.Complete);
    }
    [Fact]
    public void An_explicit_zero_plan_is_distinguished_from_an_unreported_plan_inside_a_partial_total()
    {
        var result=Read(Order("1",0),Order("2",null,"No informado en origen"));
        Assert.Equal(0m,result.Metrics.Forecast.KnownSubtotal);Assert.Equal(1,result.Metrics.Forecast.KnownCount);
        Assert.Null(result.Metrics.Forecast.Value);Assert.False(result.Metrics.Forecast.Complete);
    }
    [Fact]
    public void Changed_balance_and_source_conflicts_cannot_certify_a_projection()
    {
        var row=Order("1",80); row=row with { Calculated=row.Calculated with { Pending=40 } };
        Assert.False(SalesDashboardEngine.SourcePlanBalancesCovered([row],"2026-10"));
        Assert.Null(Read(row).Metrics.Forecast.Value);
        Assert.False(SalesDashboardEngine.SourcePlanBalancesCovered([Order("1",80,"Saldo diferente")],"2026-10"));
    }
    [Fact]
    public void Explicit_manual_monthly_plan_takes_precedence_over_source_snapshot()
    {
        var row=Order("1",80) with { Forecast=[new("2026-10",50)] };
        Assert.Equal(50m,Read(row).Metrics.Forecast.Value);
        Assert.Equal(50m,SalesControlEngine.Planned(row,"2026-10"));
    }
    [Fact]
    public void Source_control_closes_against_the_configurable_compliance_base_and_never_readds_excluded_sales()
    {
        var id=Guid.NewGuid();var a=new DashboardSale(id,"Informe ficticio","1","FE01","1",new(2026,10,2),"Cliente ficticio","1","Incluida","Asesora",200,false);
        var result=SalesDashboardEngine.Calculate(new("2026-10",1,[id],100,[],["Excluida"],Cutoff),[new(id,"Informe ficticio",1,Cutoff)],
            [a,a with {RowKey="2",Number="2",Line="Excluida",Amount=600}],[Order("1",80)],Cutoff,true,true,true);
        Assert.Equal(800m,result.Metrics.SalesTotal.Value);Assert.Equal(200m,result.Metrics.ComplianceBase.Value);
        Assert.Equal(280m,result.Metrics.ClosureProjected);
    }
    [Fact]
    public void New_or_changed_financial_rows_invalidate_the_imported_source_balance_coverage()
    {
        var id=Guid.NewGuid();var sale=new DashboardSale(id,"Informe ficticio","1","FE01","1",new(2026,10,2),"Cliente ficticio","1","Línea","Asesora",200,false);
        var snapshot=new ControlMonthly[]{new(id,"Informe ficticio","1",["1"],"FE01","1",sale.Date,sale.Client,200,false)};
        Assert.True(SalesDashboardEngine.SourcePlanSalesCurrent(snapshot,[sale],[id]));
        Assert.False(SalesDashboardEngine.SourcePlanSalesCurrent(snapshot,[sale with {Amount=220}],[id]));
        Assert.False(SalesDashboardEngine.SourcePlanSalesCurrent(snapshot,[sale with {Op="2"}],[id]));
    }
}
