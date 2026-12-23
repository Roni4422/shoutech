using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
namespace ShouTech.Infrastructure;

/// <summary>Metadata-only attachment repository; every query is scoped by company and active rows.
/// Migration 098 generalized the store with owner_kind/owner_ref (PURDOC legacy,
/// SALDOC sales documents, PARTY parties) — one table, no parallel structure.</summary>
public sealed class PurchaseDocumentAttachmentRepository:IPurchaseDocumentAttachmentRepository
{
    private readonly string _provider,_connection;private bool Pg=>_provider=="PostgreSQL";
    private const string Columns="attachment_id,company_id,document_id,storage_key,original_name,media_type,byte_length,sha256,uploaded_by,uploaded_at,owner_kind,owner_ref";
    public PurchaseDocumentAttachmentRepository(string provider,string connection){if(string.IsNullOrWhiteSpace(connection))throw new ArgumentException("Connection string is required.",nameof(connection));_provider=GlPosting.NormalizeProvider(provider);_connection=connection;}
    public async Task AddAsync(PurchaseDocumentAttachment a,CancellationToken ct=default)
    {await using var c=Open();await c.OpenAsync(ct).ConfigureAwait(false);await using var q=Cmd(c,"INSERT INTO purchase_document_attachments(attachment_id,company_id,document_id,storage_key,original_name,media_type,byte_length,sha256,uploaded_by,uploaded_at,is_deleted,owner_kind,owner_ref) VALUES(@id,@c,@d,@k,@n,@m,@l,@h,@u,@at,@false,@ok,@oref)");Bind(q,a);await q.ExecuteNonQueryAsync(ct).ConfigureAwait(false);}
    public async Task<IReadOnlyList<PurchaseDocumentAttachment>> ListAsync(Guid company,long doc,CancellationToken ct=default)
    {await using var c=Open();await c.OpenAsync(ct).ConfigureAwait(false);var rows=new List<PurchaseDocumentAttachment>();await using var q=Cmd(c,"SELECT "+Columns+" FROM purchase_document_attachments WHERE company_id=@c AND document_id=@d AND owner_kind='PURDOC' AND is_deleted="+(Pg?"false":"0")+" ORDER BY uploaded_at DESC");Add(q,"@c",Co(company));Add(q,"@d",doc);await using var r=await q.ExecuteReaderAsync(ct).ConfigureAwait(false);while(await r.ReadAsync(ct).ConfigureAwait(false))rows.Add(Read(r));return rows;}
    public async Task<IReadOnlyList<PurchaseDocumentAttachment>> ListByOwnerAsync(Guid company,string ownerKind,string ownerRef,CancellationToken ct=default)
    {await using var c=Open();await c.OpenAsync(ct).ConfigureAwait(false);var rows=new List<PurchaseDocumentAttachment>();await using var q=Cmd(c,"SELECT "+Columns+" FROM purchase_document_attachments WHERE company_id=@c AND owner_kind=@ok AND owner_ref=@oref AND is_deleted="+(Pg?"false":"0")+" ORDER BY uploaded_at DESC");Add(q,"@c",Co(company));Add(q,"@ok",ownerKind);Add(q,"@oref",ownerRef);await using var r=await q.ExecuteReaderAsync(ct).ConfigureAwait(false);while(await r.ReadAsync(ct).ConfigureAwait(false))rows.Add(Read(r));return rows;}
    public async Task<PurchaseDocumentAttachment?> FindAsync(Guid company,Guid id,CancellationToken ct=default)
    {await using var c=Open();await c.OpenAsync(ct).ConfigureAwait(false);await using var q=Cmd(c,"SELECT "+Columns+" FROM purchase_document_attachments WHERE company_id=@c AND attachment_id=@id AND is_deleted="+(Pg?"false":"0"));Add(q,"@c",Co(company));Add(q,"@id",Id(id));await using var r=await q.ExecuteReaderAsync(ct).ConfigureAwait(false);return await r.ReadAsync(ct).ConfigureAwait(false)?Read(r):null;}
    public async Task<bool> PartyExistsAsync(Guid company,string partyId,CancellationToken ct=default)
    {
        await using var c=Open();await c.OpenAsync(ct).ConfigureAwait(false);
        string code;
        await using(var q=Cmd(c,"SELECT company_code FROM companies WHERE CAST(company_id AS TEXT)=@key OR company_code=@key")){Add(q,"@key",company.ToString("D"));var v=await q.ExecuteScalarAsync(ct).ConfigureAwait(false);code=v is null or DBNull?company.ToString("D"):Convert.ToString(v,CultureInfo.InvariantCulture)!;}
        await using var p=Cmd(c,"SELECT COUNT(*) FROM parties WHERE company_id=@code AND id=@id AND is_deleted="+(Pg?"false":"0"));
        Add(p,"@code",code);Add(p,"@id",partyId);
        return Convert.ToInt64(await p.ExecuteScalarAsync(ct).ConfigureAwait(false),CultureInfo.InvariantCulture)>0;
    }
    /// <summary>Live-record probe for the migration-186 attachment
    /// owners (cheques/manufacturing/HR/assets/CRM): the subject
    /// table and key column come from the fixed DocArchive registry
    /// descriptors via AttachmentOwnerKind, never from caller text.
    /// Company scope accepts the code or the Guid form.</summary>
    public async Task<bool> OwnerExistsAsync(Guid company,string ownerKind,string ownerRef,CancellationToken ct=default)
    {
        var table=AttachmentOwnerKind.SubjectTableFor(ownerKind);
        if(table is null||string.IsNullOrWhiteSpace(ownerRef))return false;
        var keyColumn=table switch{
            "fixed_assets"=>"asset_id","crm_leads"=>"lead_id","crm_opportunities"=>"opp_id",
            "crm_activities"=>"activity_id","crm_campaigns"=>"campaign_id",
            "crm_service_requests"=>"request_id",_=>"id"};
        await using var c=Open();await c.OpenAsync(ct).ConfigureAwait(false);
        if(!PartyLedger.TableExists(c,null,_provider,table))return false;
        await using var q=Cmd(c,$"SELECT COUNT(*) FROM {table} WHERE CAST({keyColumn} AS TEXT)=@ref AND is_deleted="+(Pg?"false":"0")+" AND (CAST(company_id AS TEXT)=@guid OR CAST(company_id AS TEXT) IN (SELECT company_code FROM companies WHERE CAST(company_id AS TEXT)=@guid))");
        Add(q,"@ref",ownerRef.Trim());Add(q,"@guid",company.ToString("D"));
        return Convert.ToInt64(await q.ExecuteScalarAsync(ct).ConfigureAwait(false),CultureInfo.InvariantCulture)>0;
    }
    public async Task SoftDeleteAsync(Guid company,Guid id,string actor,CancellationToken ct=default)
    {await using var c=Open();await c.OpenAsync(ct).ConfigureAwait(false);await GuardLegalHoldAsync(c,company,id,ct).ConfigureAwait(false);await using var q=Cmd(c,"UPDATE purchase_document_attachments SET is_deleted="+(Pg?"true":"1")+",deleted_by=@u,deleted_at="+(Pg?"now()":"datetime('now') ")+" WHERE company_id=@c AND attachment_id=@id AND is_deleted="+(Pg?"false":"0"));Add(q,"@u",actor);Add(q,"@c",Co(company));Add(q,"@id",Id(id));if(await q.ExecuteNonQueryAsync(ct).ConfigureAwait(false)!=1)throw new InvalidOperationException("Attachment is missing or already deleted.");}
    public async Task RestoreAsync(Guid company,Guid id,CancellationToken ct=default)
    {
        await using var c=Open();
        await c.OpenAsync(ct).ConfigureAwait(false);
        await using var q=Cmd(c,"UPDATE purchase_document_attachments SET is_deleted="+(Pg?"false":"0")+",deleted_by=NULL,deleted_at=NULL WHERE company_id=@c AND attachment_id=@id AND is_deleted="+(Pg?"true":"1"));
        Add(q,"@c",Co(company));Add(q,"@id",Id(id));
        if(await q.ExecuteNonQueryAsync(ct).ConfigureAwait(false)!=1)
            throw new InvalidOperationException("Attachment metadata could not be restored after an audit failure.");
    }

    /// <summary>Legal hold (migration 170) covers the document's
    /// attachments too: a soft-deleted attachment drops out of
    /// backup collection, so deleting one under hold would defeat
    /// preservation. Registry company keys are company codes while
    /// attachments key by Guid, so both forms are matched. A
    /// pre-170 database has no registry and no holds.</summary>
    private async Task GuardLegalHoldAsync(System.Data.Common.DbConnection c,Guid company,Guid id,CancellationToken ct)
    {
        if(!PartyLedger.TableExists(c,null,_provider,"doc_archive_state"))return;
        string? ownerKind,ownerRef;long documentId;
        await using(var q=Cmd(c,"SELECT owner_kind,document_id,owner_ref FROM purchase_document_attachments WHERE company_id=@c AND attachment_id=@id AND is_deleted="+(Pg?"false":"0"))){Add(q,"@c",Co(company));Add(q,"@id",Id(id));await using var r=await q.ExecuteReaderAsync(ct).ConfigureAwait(false);if(!await r.ReadAsync(ct).ConfigureAwait(false))return;ownerKind=r.IsDBNull(0)?null:r.GetString(0);documentId=Convert.ToInt64(r.GetValue(1),CultureInfo.InvariantCulture);ownerRef=r.IsDBNull(2)?null:r.GetString(2);}
        // Migration 186: every registry subject owner is covered, not
        // only sales/purchase documents; owner_ref carries the subject
        // key (legacy document owners fall back to document_id).
        var table=AttachmentOwnerKind.SubjectTableFor(ownerKind);
        if(table is null)return;
        var subjectKey=!string.IsNullOrWhiteSpace(ownerRef)?ownerRef.Trim():documentId.ToString(CultureInfo.InvariantCulture);
        await using var h=Cmd(c,"SELECT COUNT(*) FROM doc_archive_state WHERE subject_table=@t AND subject_key=@k AND legal_hold="+(Pg?"true":"1")+" AND (company_id=@guid OR company_id IN (SELECT company_code FROM companies WHERE CAST(company_id AS TEXT)=@guid))");
        Add(h,"@t",table);Add(h,"@k",subjectKey);Add(h,"@guid",company.ToString("D"));
        if(Convert.ToInt64(await h.ExecuteScalarAsync(ct).ConfigureAwait(false),CultureInfo.InvariantCulture)>0)
            throw new AppError(ErrorCodes.LegalHoldBlocksPurge,"The document is under legal hold and cannot be permanently deleted.");
    }
    private void Bind(DbCommand q,PurchaseDocumentAttachment a){Add(q,"@id",Id(a.Id));Add(q,"@c",Co(a.CompanyId));Add(q,"@d",a.DocumentId);Add(q,"@k",a.StorageKey);Add(q,"@n",a.OriginalName);Add(q,"@m",a.MediaType);Add(q,"@l",a.ByteLength);Add(q,"@h",a.Sha256);Add(q,"@u",a.UploadedBy);Add(q,"@at",a.UploadedAt);Add(q,"@false",Pg?(object)false:0);Add(q,"@ok",a.OwnerKind);Add(q,"@oref",(object?)a.OwnerRef??DBNull.Value);}
    private PurchaseDocumentAttachment Read(DbDataReader r)=>new(Guid.Parse(Convert.ToString(r.GetValue(0),CultureInfo.InvariantCulture)!),Guid.Parse(Convert.ToString(r.GetValue(1),CultureInfo.InvariantCulture)!),Convert.ToInt64(r.GetValue(2),CultureInfo.InvariantCulture),Convert.ToString(r.GetValue(3),CultureInfo.InvariantCulture)!,Convert.ToString(r.GetValue(4),CultureInfo.InvariantCulture)!,Convert.ToString(r.GetValue(5),CultureInfo.InvariantCulture)!,Convert.ToInt64(r.GetValue(6),CultureInfo.InvariantCulture),Convert.ToString(r.GetValue(7),CultureInfo.InvariantCulture)!,Convert.ToString(r.GetValue(8),CultureInfo.InvariantCulture)!,Convert.ToDateTime(r.GetValue(9),CultureInfo.InvariantCulture),r.IsDBNull(10)?AttachmentOwnerKind.PurchaseDocument:r.GetString(10),r.IsDBNull(11)?null:r.GetString(11));
    private object Co(Guid id)=>Pg?id:id.ToString("D");private object Id(Guid id)=>Pg?id:id.ToString("D");
    private DbConnection Open()=>Pg?new GuardedPgConnection(_connection):new SqliteConnection(_connection);
    private static DbCommand Cmd(DbConnection c,string sql){var q=c.CreateCommand();q.CommandText=sql;return q;}
    private static void Add(DbCommand q,string n,object v){var p=q.CreateParameter();p.ParameterName=n;p.Value=v;q.Parameters.Add(p);}
}
