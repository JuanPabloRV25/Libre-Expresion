using Portal.Application.Commercial.Rmfc;

namespace Portal.UnitTests;

public sealed class LegacyDocumentPairingTests
{
    private static RmfcPreparation Prepared(bool legacy, bool duplicate = false)
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();var c=Guid.NewGuid();
        RmfcSourceRow Source(Guid id,string type)=>new() { Id=id,ImportedFinalRow=legacy,
            SourceProfile=legacy?"legacy-control-remisiones-v1":null,McnTipoDoc=type };
        RmfcRow Row(Guid id,string type,string number,string balance)=>new() { Id=id,SourceRowIds=[id],Date=new(2026,8,25),
            Op="00123",Client="Cliente ficticio",Product="Referencia de prueba",ProductCode="",DocumentType=type,
            DocumentNumber=number,Quantity=50,Partial=123.45m,Balance=balance };
        var sources=new List<RmfcSourceRow>{Source(a,"RM01"),Source(b,"FE01")};
        var rows=new List<RmfcRow>{Row(a,"RM01","001","0"),Row(b,"FE01","002","NA")};
        if(duplicate){sources.Add(Source(c,"RM01"));rows.Add(Row(c,"RM01","003","0"));}
        return new(sources.ToArray(),rows.ToArray(),[],[]);
    }
    [Fact]
    public void Approved_final_profile_pairs_without_unavailable_sku_and_preserves_different_document_balances()
    {
        var layout=RmfcDocuments.Project(Prepared(true),new());var row=Assert.Single(layout.Rows);
        Assert.Equal("FE01",row.Documents[1].DocumentType);Assert.Empty(layout.UnlinkedDocuments);
        Assert.Equal(50m,row.Quantity);Assert.Equal(123.45m,row.Partial);Assert.Equal("0",row.Balance);
    }
    [Fact]
    public void Ordinary_missing_sku_and_ambiguous_final_pairs_do_not_gain_links()
    {
        Assert.Single(RmfcDocuments.Project(Prepared(false),new()).UnlinkedDocuments);
        var ambiguous=RmfcDocuments.Project(Prepared(true,true),new());
        Assert.Single(ambiguous.UnlinkedDocuments);Assert.All(ambiguous.Rows,r=>Assert.Null(r.Documents[1].RowId));
    }
    [Fact]
    public void Saved_unlink_decision_remains_authoritative()
    {
        var prepared=Prepared(true);var decisions=new RmfcDecisions();
        decisions.Documents.Add(new(prepared.Rows[0].Id,null,"",""));
        var layout=RmfcDocuments.Project(prepared,decisions);
        Assert.Null(Assert.Single(layout.Rows).Documents[1].RowId);Assert.Single(layout.UnlinkedDocuments);
    }
}
