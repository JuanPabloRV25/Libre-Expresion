using Portal.Application.Commercial.Trafico;

namespace Portal.UnitTests;

public sealed class TraficoSourceOriginTests
{
    [Fact]
    public void Editing_and_restoring_manual_fields_preserves_original_delivery_provenance()
    {
        var origin=new TraficoDeliveryOrigin("Control ficticio.xlsx",new('a',64),"OPS GENERAL",[315]);
        var current=new TraficoValueEdits([],TraficoManualValues.EmptyValues)
            {SourceDelivery=new(2026,11,10),SourceDeliveryOrigin=origin};
        var edited=TraficoManualValues.Merge(current,new(["delivery"],TraficoManualValues.EmptyValues with {Delivery=null}),false);
        Assert.Contains("delivery",edited.Fields);Assert.Null(edited.Values.Delivery);
        Assert.Equal(origin,edited.SourceDeliveryOrigin);Assert.Equal(current.SourceDelivery,edited.SourceDelivery);
        var restored=TraficoManualValues.Merge(edited,null,true);
        Assert.Empty(restored.Fields);Assert.Equal(origin,restored.SourceDeliveryOrigin);
        Assert.Equal(current.SourceDelivery,restored.SourceDelivery);
    }
}
