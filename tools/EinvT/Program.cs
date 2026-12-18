// EinvHarness — Gulf e-invoicing + tax-system governance proof
// (SQLite, real posting + e-invoice code, TEMPLATE data only).
//   A: schema 142/143 objects exist; template config saves/loads.
//   B: Saudi standard invoice generates, validates, chains (ICV/PIH),
//      and clears through a fake transport with a template cert.
//   C: Saudi simplified invoice signs, carries 9-tag QR, reports.
//   D: credit note inherits subtype, references original + reason.
//   E: invalid template VAT is refused with a stored record.
//   F: UAE tax invoice 380 and commercial invoice 480 generate.
//   G: tax-system coverage — per-document choice, return inheritance,
//      POS posting stamp, register programs.
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

const string Actor = "einv-harness";
const string CompanyCode = "EGHC";
// TEMPLATE identifiers — not a real taxpayer.
const string TemplateSaudiVat = "300000000000003";
const string TemplateBuyerVat = "310000000000003";
const string TemplateUaeTrn = "100000000000003";

var root = Path.Combine(Path.GetTempPath(), "einv-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "eghc.db");
var cs = $"Data Source={dbPath};";
var companyId = Guid.NewGuid();

var pass = 0;
var fail = 0;
void Check(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} - {name}{(condition || detail.Length == 0 ? "" : " | " + detail)}");
    if (condition) pass++; else fail++;
}

void Exec(string sql)
{
    using var connection = new SqliteConnection(cs);
    connection.Open();
    using var cmd = connection.CreateCommand();
    cmd.CommandText = sql;
    cmd.ExecuteNonQuery();
}

decimal Scalar(string sql)
{
    using var connection = new SqliteConnection(cs);
    connection.Open();
    using var cmd = connection.CreateCommand();
    cmd.CommandText = sql;
    var value = cmd.ExecuteScalar();
    return value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
}

string ScalarText(string sql)
{
    using var connection = new SqliteConnection(cs);
    connection.Open();
    using var cmd = connection.CreateCommand();
    cmd.CommandText = sql;
    return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
}

// ---------------------------------------------------------------- setup
var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("A0 schema migrates (through 143)", migration.Success, migration.Message);
Check("A1 migrations 142/143 objects exist",
    Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('einvoice_config','einvoice_chain','einvoice_submissions')") == 3
    && Scalar("SELECT COUNT(*) FROM pragma_table_info('party_addresses') WHERE name IN ('building_no','district')") == 2);

var settings = AppCfgSvc.Current;
settings.ConnectionStrings["Default"] = new ConnectionStringSettings { Provider = "SQLite", ConnectionString = dbPath };
settings.Database ??= new DatabaseSettings();
settings.Database.DefaultProvider = "SQLite";
AppState.SetCompany(CompanyCode, "Template Gulf Co", "Template Gulf Co");
AppHost.Permissions.GrantAllCatalogPermissions(Actor);

Exec($"INSERT INTO companies (company_id, company_code, company_name, company_name_en, commercial_registration) VALUES ('{companyId:D}', '{CompanyCode}', 'Template Gulf Co', 'Template Gulf Co', '1010000001');");
Exec($"""
    INSERT INTO company_tax_settings(company_code, country_code, tax_enabled, tax_scheme) VALUES ('{CompanyCode}', 'SA', 1, 'VAT');
    INSERT INTO tax_programs (company_code, program_code, program_name, program_kind, calculation_basis, compounding_order, liability_account_code, recoverable_account_code, effective_from, is_default, is_active, created_by, country_code)
      VALUES ('{CompanyCode}', 'DEFAULT', 'Saudi Arabia tax', 'VAT', 'Exclusive', 0, '2205', '1205', '2026-01-01', 1, 1, '{Actor}', 'SA');
    INSERT INTO tax_programs (company_code, program_code, program_name, program_kind, calculation_basis, compounding_order, liability_account_code, recoverable_account_code, effective_from, is_default, is_active, created_by, country_code)
      VALUES ('{CompanyCode}', 'AE', 'UAE tax', 'VAT', 'Exclusive', 0, '2207', '1207', '2026-01-01', 0, 1, '{Actor}', 'AE');
    INSERT INTO company_tax_rules (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment, rate, calculation_mode, is_recoverable, output_account_code, input_account_code, effective_from, is_default, is_active, program_code)
      VALUES ('{CompanyCode}', 'SA', 'SA-VAT15', 'Saudi VAT 15%', 'VAT', 'Standard', 15, 'Exclusive', 1, '2205', '1205', '2026-01-01', 1, 1, 'DEFAULT');
    INSERT INTO company_tax_rules (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment, rate, calculation_mode, is_recoverable, output_account_code, input_account_code, effective_from, is_default, is_active, program_code)
      VALUES ('{CompanyCode}', 'AE', 'AE-VAT5', 'UAE VAT 5%', 'VAT', 'Standard', 5, 'Exclusive', 1, '2207', '1207', '2026-01-01', 1, 1, 'AE');
    """);

var structure = new AccountingStructureRepository("SQLite", cs);
await structure.CreateFiscalYearAsync(companyId, 2026, Actor);

foreach (var (code, name, type) in new[]
{
    ("131", "Cash", "ASSET"), ("132", "Bank", "ASSET"), ("1201", "Receivable", "ASSET"), ("1203", "Inventory", "ASSET"),
    ("1205", "Input VAT SA", "ASSET"), ("1207", "Input VAT AE", "ASSET"), ("2201", "Payable", "LIABILITY"),
    ("2205", "Output VAT SA", "LIABILITY"), ("2207", "Output VAT AE", "LIABILITY"),
    ("301", "Sales", "REVENUE"), ("302", "Sales Returns", "REVENUE"),
    ("401", "COGS", "EXPENSE"), ("402", "Purchases", "EXPENSE"), ("403", "Purchase Returns", "EXPENSE"), ("415", "PPV", "EXPENSE")
})
    Exec($"INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ('{Guid.NewGuid():D}', '{companyId:D}', '{code}', '{name}', '{type}', 1, 1, 0);");

Exec($"INSERT INTO materials (material_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-42', 'Item 42', 1, 0, 'WeightedAvg', 0, 0);");
Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name, warehouse_name_en, is_active, is_deleted) VALUES (1, '{CompanyCode}', 'WH-01', 'Main', 'Main', 1, 0);");
Exec($"INSERT INTO material_stock_balances (company_id, warehouse_id, material_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, is_deleted) VALUES ('{CompanyCode}', 1, 42, 10000, 0, 40, 40, 400000, 0);");

async Task<Party> SavePartyAsync(string kind, string code, string name)
{
    var repo = new MasterCardRepository("SQLite", cs);
    var party = new Party { Kind = kind, Code = code, NameEn = name, CreditLimit = 1000000m };
    await repo.SavePartyAsync(CompanyCode, party, Actor);
    return party;
}

var buyer = await SavePartyAsync("C", "CUS-EG", "Template Buyer Co");
var walkin = await SavePartyAsync("C", "CUS-WALK", "Walk-in Customer");
Exec($"""
    UPDATE parties SET tax_no = '{TemplateBuyerVat}', commercial_reg_no = '1010000002', address = 'Olaya Street'
    WHERE company_id = '{CompanyCode}' AND code = 'CUS-EG';
    INSERT INTO party_addresses (id, company_id, party_id, kind, city, country, postal_code, address, is_default, is_active, building_no, district)
    SELECT '{Guid.NewGuid():D}', '{CompanyCode}', id, 'Billing', 'Riyadh', 'SA', '12345', 'Olaya Street', 1, 1, '1234', 'Al Olaya'
    FROM parties WHERE company_id = '{CompanyCode}' AND code = 'CUS-EG';
    """);

var docDate = new DateTime(2026, 3, 10);

InvDoc PostSales(Party party, string partyName, string currency, string program, string taxCode, decimal rate, decimal price)
{
    var doc = new InvDoc
    {
        Kind = InvDocKind.SalesInvoice,
        DocNo = InvRepo.NextDocNo(InvDocKind.SalesInvoice),
        DocDate = docDate,
        PartyId = party.LedgerId,
        PartyCode = party.Code,
        PartyName = partyName,
        WarehouseId = 1,
        CurrencyCode = currency,
        ExchangeRate = 1m,
        PaymentMethod = InvPaymentMethod.Credit,
        TaxCode = taxCode,
        TaxProgramCode = program,
        DefaultTaxRate = rate,
        Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Description = "Item 42", Unit = "pcs", Qty = 2m, UnitPrice = price, TaxCode = taxCode, TaxRate = rate, WarehouseId = 1 } }
    };
    InvRepo.SaveDraft(doc);
    InvRepo.Post(doc.DocId, InvDocKind.SalesInvoice, Actor);
    return InvRepo.Load(doc.DocId, InvDocKind.SalesInvoice)!;
}

// Template Saudi configuration (not a real taxpayer).
EinvSvc.SaveConfig(new EinvConfig("SA", TemplateSaudiVat, "Template Saudi Co", "King Fahd Road",
    "1234", "Al Olaya", "Riyadh", "12345", "sandbox", true, "none", "template"), Actor);
Check("A2 template config saves and loads",
    EinvSvc.LoadConfig() is { CountryCode: "SA", Enabled: true } loaded && loaded.VatNumber == TemplateSaudiVat);

// ------------------------------------------------- B: Saudi standard
var standard = PostSales(buyer, "Template Buyer Co", "SAR", "DEFAULT", "SA-VAT15", 15m, 1000m);
var stdRecord = EinvSvc.Generate(standard.DocId, InvDocKind.SalesInvoice, Actor);
Check("B1 standard invoice generates validated", stdRecord.Status == "validated", stdRecord.Status);
var stdXml = stdRecord.XmlText;
Check("B2 XML is standard 388 with ICV 1 and buyer VAT",
    stdXml.Contains("0100000") && stdXml.Contains(">388<") && stdXml.Contains(TemplateBuyerVat)
    && stdRecord.Icv == 1, stdXml[..Math.Min(200, stdXml.Length)]);
Check("B3 stored hash recomputes from the XML",
    EinvXml.ComputeHash(stdXml) == stdRecord.Hash);
Check("B4 QR payload present", stdRecord.QrPayload.Length > 0);

var standard2 = PostSales(buyer, "Template Buyer Co", "SAR", "DEFAULT", "SA-VAT15", 15m, 500m);
var std2Record = EinvSvc.Generate(standard2.DocId, InvDocKind.SalesInvoice, Actor);
Check("B5 second invoice advances the chain (ICV 2, PIH = first hash)",
    std2Record.Icv == 2 && std2Record.XmlText.Contains(stdRecord.Hash));

// Fake transport + template certificate/CSID (no live submission).
var secrets = new MemorySecretStore();
using (var ecdsa = ECDsa.Create(ECCurve.CreateFromOid(new Oid("1.3.132.0.10"))))
{
    var request = new CertificateRequest("CN=Template EGS", ecdsa, HashAlgorithmName.SHA256);
    using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    secrets.SaveCertificate("template", cert.Export(X509ContentType.Pfx));
}
secrets.SaveCsid("template", "template-token", "template-secret");
EinvSvc.Secrets = secrets;
var transport = new FakeTransport();
EinvSvc.TransportOverride = transport;
EinvSvc.SaveConfig(new EinvConfig("SA", TemplateSaudiVat, "Template Saudi Co", "King Fahd Road",
    "1234", "Al Olaya", "Riyadh", "12345", "sandbox", true, "compliance", "template"), Actor);

transport.NextResponse = """{"clearanceStatus":"CLEARED"}""";
var cleared = await EinvSvc.SubmitSaudiAsync(stdRecord.SubmissionId, Actor);
Check("B6 standard invoice clears through the fake transport",
    cleared.Status == "cleared" && transport.LastPath.EndsWith("/invoices/clearance/single", StringComparison.Ordinal),
    cleared.Status + " " + transport.LastPath);
var duplicateRefused = false;
try { EinvSvc.Generate(standard.DocId, InvDocKind.SalesInvoice, Actor); }
catch (AppError ex) { duplicateRefused = ex.Code == ErrorCodes.EinvoiceAlreadySubmitted; }
Check("B7 duplicate generation of a cleared invoice is refused", duplicateRefused);

// ------------------------------------------------- C: Saudi simplified
var simplified = PostSales(walkin, "Walk-in Customer", "SAR", "DEFAULT", "SA-VAT15", 15m, 200m);
var simpRecord = EinvSvc.Generate(simplified.DocId, InvDocKind.SalesInvoice, Actor);
Check("C1 simplified invoice generates with subtype 0200000",
    simpRecord.Status == "validated" && simpRecord.XmlText.Contains("0200000"), simpRecord.Status);
transport.NextResponse = """{"reportingStatus":"REPORTED"}""";
var reported = await EinvSvc.SubmitSaudiAsync(simpRecord.SubmissionId, Actor);
Check("C2 simplified invoice reports through the fake transport",
    reported.Status == "reported" && transport.LastPath.EndsWith("/invoices/reporting/single", StringComparison.Ordinal),
    reported.Status + " " + transport.LastPath);
var reportedXml = reported.XmlText;
Check("C3 reported XML is signed and carries the QR reference",
    reportedXml.Contains("UBLExtensions") && reportedXml.Contains(">QR<"));
Check("C4 QR payload carries phase-2 tags incl. tag 9",
    QrTags(reported.QrPayload).Contains(9) && QrTags(reported.QrPayload).Contains(6),
    string.Join(",", QrTags(reported.QrPayload)));

// ------------------------------------------------- D: credit note
var salesReturn = new InvDoc
{
    Kind = InvDocKind.SalesReturn,
    DocNo = InvRepo.NextDocNo(InvDocKind.SalesReturn),
    DocDate = docDate,
    PartyId = buyer.LedgerId,
    PartyCode = buyer.Code,
    PartyName = "Template Buyer Co",
    WarehouseId = 1,
    CurrencyCode = "SAR",
    ExchangeRate = 1m,
    PaymentMethod = InvPaymentMethod.Credit,
    TaxProgramCode = "DEFAULT",
    TaxCode = "SA-VAT15",
    DefaultTaxRate = 15m,
    OriginalDocId = standard2.DocId,
    OriginalDocKind = InvDocKind.SalesInvoice,
    OriginalDocNo = standard2.DocNo,
    ReturnReasonCode = "DAMAGED",
    Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Description = "Item 42", Unit = "pcs", Qty = 1m, UnitPrice = 500m, TaxCode = "SA-VAT15", TaxRate = 15m, WarehouseId = 1 } }
};
InvRepo.SaveDraft(salesReturn);
InvRepo.Post(salesReturn.DocId, InvDocKind.SalesReturn, Actor);
var returnRecord = EinvSvc.Generate(salesReturn.DocId, InvDocKind.SalesReturn, Actor);
var returnXml = returnRecord.XmlText;
Check("D1 credit note is 381, standard subtype inherited, references original + reason",
    returnXml.Contains(">381<") && returnXml.Contains("0100000")
    && returnXml.Contains(standard2.DocNo) && returnXml.Contains("DAMAGED"),
    returnRecord.Status);
Check("D2 return register row carries the original system DEFAULT",
    Scalar($"SELECT COUNT(*) FROM tax_transactions WHERE company_code='{CompanyCode}' AND source_doc_id={salesReturn.DocId} AND program_code='DEFAULT'") >= 1);

// ------------------------------------------------- E: invalid config
EinvSvc.SaveConfig(new EinvConfig("SA", "123", "Template Saudi Co", "King Fahd Road",
    "1234", "Al Olaya", "Riyadh", "12345", "sandbox", true, "compliance", "template"), Actor);
var invalidDoc = PostSales(buyer, "Template Buyer Co", "SAR", "DEFAULT", "SA-VAT15", 15m, 100m);
var invalidRefused = false;
try { EinvSvc.Generate(invalidDoc.DocId, InvDocKind.SalesInvoice, Actor); }
catch (AppError ex) { invalidRefused = ex.Code == ErrorCodes.EinvoiceSellerVatInvalid; }
Check("E1 invalid seller VAT refused with EIN-9004", invalidRefused);
Check("E2 invalid generation still stored a record",
    ScalarText($"SELECT status FROM einvoice_submissions WHERE doc_id={invalidDoc.DocId} ORDER BY submission_id DESC LIMIT 1") == "generated");
EinvSvc.SaveConfig(new EinvConfig("SA", TemplateSaudiVat, "Template Saudi Co", "King Fahd Road",
    "1234", "Al Olaya", "Riyadh", "12345", "sandbox", true, "compliance", "template"), Actor);

// ------------------------------------------------- F: UAE
EinvSvc.SaveConfig(new EinvConfig("AE", TemplateUaeTrn, "Template UAE Co", "Sheikh Zayed Road",
    "1", "Trade Centre", "Dubai", "00000", "sandbox", true, "none", "template"), Actor);
var uaeDoc = PostSales(buyer, "Template Buyer Co", "AED", "AE", "AE-VAT5", 5m, 1000m);
var uaeRecord = EinvSvc.Generate(uaeDoc.DocId, InvDocKind.SalesInvoice, Actor);
var uaeXml = uaeRecord.XmlText;
Check("F1 UAE tax invoice 380 with PINT-AE ids, endpoint and due date",
    uaeRecord.Status == "validated" && uaeXml.Contains(">380<")
    && uaeXml.Contains("urn:peppol:pint:billing-1@ae-1") && uaeXml.Contains("0235")
    && uaeXml.Contains("DueDate"), uaeRecord.Status);

var uaeZero = new InvDoc
{
    Kind = InvDocKind.SalesInvoice,
    DocNo = InvRepo.NextDocNo(InvDocKind.SalesInvoice),
    DocDate = docDate,
    PartyId = buyer.LedgerId,
    PartyCode = buyer.Code,
    PartyName = "Template Buyer Co",
    WarehouseId = 1,
    CurrencyCode = "AED",
    ExchangeRate = 1m,
    PaymentMethod = InvPaymentMethod.Credit,
    TaxProgramCode = "AE",
    Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Description = "Item 42", Unit = "pcs", Qty = 1m, UnitPrice = 100m, TaxRate = 0m, WarehouseId = 1 } }
};
InvRepo.SaveDraft(uaeZero);
InvRepo.Post(uaeZero.DocId, InvDocKind.SalesInvoice, Actor);
var uaeZeroRecord = EinvSvc.Generate(uaeZero.DocId, InvDocKind.SalesInvoice, Actor);
Check("F2 UAE zero-rated-only document is a commercial invoice 480",
    uaeZeroRecord.Status == "validated" && uaeZeroRecord.XmlText.Contains(">480<"), uaeZeroRecord.Status);

// ------------------------------------------------- G: coverage
Check("G1 per-document choice preserved (AE register + GL account)",
    Scalar($"SELECT COUNT(*) FROM tax_transactions WHERE company_code='{CompanyCode}' AND source_doc_id={uaeDoc.DocId} AND program_code='AE' AND tax_amount=100") == 1
    && ScalarText($"SELECT tax_program_code FROM sales_documents WHERE doc_id={uaeDoc.DocId}") == "AE");

// Switch the company default to AE; a return of the SA invoice with
// no explicit program must still inherit DEFAULT.
Exec($"UPDATE tax_programs SET is_default = CASE program_code WHEN 'AE' THEN 1 ELSE 0 END WHERE company_code='{CompanyCode}';");
var inheritReturn = new InvDoc
{
    Kind = InvDocKind.SalesReturn,
    DocNo = InvRepo.NextDocNo(InvDocKind.SalesReturn),
    DocDate = docDate,
    PartyId = buyer.LedgerId,
    PartyCode = buyer.Code,
    PartyName = "Template Buyer Co",
    WarehouseId = 1,
    CurrencyCode = "SAR",
    ExchangeRate = 1m,
    PaymentMethod = InvPaymentMethod.Credit,
    OriginalDocId = standard.DocId,
    OriginalDocKind = InvDocKind.SalesInvoice,
    OriginalDocNo = standard.DocNo,
    ReturnReasonCode = "DAMAGED",
    Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Description = "Item 42", Unit = "pcs", Qty = 1m, UnitPrice = 1000m, TaxRate = 15m, WarehouseId = 1 } }
};
InvRepo.SaveDraft(inheritReturn);
InvRepo.Post(inheritReturn.DocId, InvDocKind.SalesReturn, Actor);
Check("G2 return inherits the original system after the default switch",
    ScalarText($"SELECT tax_program_code FROM sales_documents WHERE doc_id={inheritReturn.DocId}") == "DEFAULT"
    && Scalar($"SELECT COUNT(*) FROM tax_transactions WHERE company_code='{CompanyCode}' AND source_doc_id={inheritReturn.DocId} AND program_code='DEFAULT'") >= 1,
    ScalarText($"SELECT tax_program_code FROM sales_documents WHERE doc_id={inheritReturn.DocId}"));
Exec($"UPDATE tax_programs SET is_default = CASE program_code WHEN 'DEFAULT' THEN 1 ELSE 0 END WHERE company_code='{CompanyCode}';");

// POS posting path stamps the company system.
var posDoc = new InvDoc
{
    Kind = InvDocKind.PosSale,
    DocNo = InvRepo.NextDocNo(InvDocKind.PosSale),
    DocDate = docDate,
    PartyId = walkin.LedgerId,
    PartyCode = walkin.Code,
    PartyName = "Walk-in Customer",
    WarehouseId = 1,
    CurrencyCode = "SAR",
    ExchangeRate = 1m,
    PaymentMethod = InvPaymentMethod.Cash,
    TaxProgramCode = TaxSvc.GetDefaultProgramCode(),
    TaxCode = TaxSvc.GetDefaultCode(),
    DefaultTaxRate = TaxSvc.GetDefaultRate(),
    Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Description = "Item 42", Unit = "pcs", Qty = 1m, UnitPrice = 100m, TaxCode = TaxSvc.GetDefaultCode(), TaxRate = TaxSvc.GetDefaultRate(), WarehouseId = 1 } }
};
InvRepo.SaveDraft(posDoc);
InvRepo.Post(posDoc.DocId, InvDocKind.PosSale, Actor);
Check("G3 POS sale posts under the company system with register row",
    ScalarText($"SELECT tax_program_code FROM sales_documents WHERE doc_id={posDoc.DocId}") == "DEFAULT"
    && Scalar($"SELECT COUNT(*) FROM tax_transactions WHERE company_code='{CompanyCode}' AND source_doc_id={posDoc.DocId} AND program_code='DEFAULT' AND tax_amount=15") == 1);

// Purchase invoice under the default system writes the INPUT register.
var supplier = await SavePartyAsync("S", "SUP-EG", "Template Supplier Co");
var purchase = new InvDoc
{
    Kind = InvDocKind.PurchaseInvoice,
    DocNo = InvRepo.NextDocNo(InvDocKind.PurchaseInvoice),
    DocDate = docDate,
    PartyId = supplier.LedgerId,
    PartyCode = supplier.Code,
    PartyName = "Template Supplier Co",
    WarehouseId = 1,
    CurrencyCode = "SAR",
    ExchangeRate = 1m,
    TaxProgramCode = "DEFAULT",
    TaxCode = "SA-VAT15",
    DefaultTaxRate = 15m,
    Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Description = "Item 42", Unit = "pcs", Qty = 1m, UnitPrice = 1000m, TaxCode = "SA-VAT15", TaxRate = 15m, WarehouseId = 1 } }
};
InvRepo.SaveDraft(purchase);
InvRepo.Post(purchase.DocId, InvDocKind.PurchaseInvoice, Actor);
Check("G4 purchase invoice INPUT register carries program DEFAULT",
    Scalar($"SELECT COUNT(*) FROM tax_transactions WHERE company_code='{CompanyCode}' AND source_doc_id={purchase.DocId} AND program_code='DEFAULT' AND tax_amount=150") == 1);

Console.WriteLine($"EinvHarness: {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;

static List<int> QrTags(string payload)
{
    var bytes = Convert.FromBase64String(payload);
    var tags = new List<int>();
    var i = 0;
    while (i + 1 < bytes.Length)
    {
        tags.Add(bytes[i]);
        i += 2 + bytes[i + 1];
    }
    return tags;
}

sealed class MemorySecretStore : IEinvSecretStore
{
    private readonly Dictionary<string, byte[]> _certs = new();
    private readonly Dictionary<string, byte[]> _keys = new();
    private readonly Dictionary<string, (string, string)> _csids = new();
    public X509Certificate2? LoadCertificate(string certRef)
        => _certs.TryGetValue(certRef, out var pfx) ? X509CertificateLoader.LoadPkcs12(pfx, null) : null;
    public (string Token, string Secret)? LoadCsid(string certRef)
        => _csids.TryGetValue(certRef, out var pair) ? pair : null;
    public void SavePrivateKey(string certRef, byte[] pkcs8) => _keys[certRef] = pkcs8;
    public byte[]? LoadPrivateKey(string certRef) => _keys.TryGetValue(certRef, out var k) ? k : null;
    public void SaveCertificate(string certRef, byte[] pfx) => _certs[certRef] = pfx;
    public void SaveCsid(string certRef, string token, string secret) => _csids[certRef] = (token, secret);
}

sealed class FakeTransport : HttpMessageHandler
{
    public string NextResponse { get; set; } = "{}";
    public string LastPath { get; private set; } = string.Empty;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastPath = request.RequestUri?.AbsolutePath ?? string.Empty;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(NextResponse)
        });
    }
}
