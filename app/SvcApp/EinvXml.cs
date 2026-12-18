using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ShouTech.App.Reporting.Invoices;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>Seller/buyer identity an e-invoice is generated from.</summary>
public sealed record EinvParty(
    string Name,
    string VatNumber,
    string CommercialReg,
    string Street,
    string BuildingNo,
    string District,
    string City,
    string PostalZone,
    string CountryCode);

/// <summary>One validation finding; Code is a catalog code from
/// <see cref="ErrorCodes"/> and Detail is the rule-specific text.</summary>
public sealed record EinvIssue(string Code, string Detail);

/// <summary>A generated e-invoice before any authority submission.</summary>
public sealed record EinvDocument(
    string CountryCode,
    string Uuid,
    long Icv,
    string Xml,
    string Hash,
    string QrPayload,
    bool IsStandard,
    IReadOnlyList<EinvIssue> Issues)
{
    public bool IsValid => Issues.Count == 0;
}

/// <summary>
/// Gulf e-invoice XML generation, hashing, QR payloads and local
/// validation (Saudi ZATCA UBL 2.1 profile and UAE Peppol PINT-AE).
/// Pure functions over an already-posted <see cref="InvDoc"/>: nothing
/// here touches the database or the network, so the harness and unit
/// tests exercise the exact production generation path.
/// </summary>
public static class EinvXml
{
    private static readonly XNamespace Cac =
        "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    private static readonly XNamespace Cbc =
        "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
    private static readonly XNamespace Ext =
        "urn:oasis:names:specification:ubl:schema:xsd:CommonExtensionComponents-2";

    /// <summary>ZATCA previous-invoice-hash seed for the first invoice:
    /// base64 SHA-256 of the ASCII string "0".</summary>
    public static readonly string FirstPih =
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes("0")));

    // ---------------------------------------------------------------- SA

    /// <summary>
    /// Builds the unsigned Saudi (ZATCA) UBL invoice. Standard (B2B)
    /// invoices carry the buyer VAT number and go through clearance;
    /// simplified invoices go through reporting. Sales returns become
    /// credit notes (type 381) referencing the original document.
    /// </summary>
    public static EinvDocument BuildSaudi(
        InvDoc doc, EinvParty seller, EinvParty buyer,
        string uuid, long icv, string previousHash, DateTime issueTime,
        bool? standardOverride = null)
    {
        var isReturn = doc.Kind == InvDocKind.SalesReturn;
        // Standard (B2B) when the buyer is a business: a valid VAT
        // number or a commercial registration / business identifier.
        // Credit notes inherit the subtype of the original invoice
        // (standardOverride, resolved by the caller from the original).
        var isStandard = standardOverride ?? IsSaudiBusinessBuyer(buyer);
        var totals = ComputeTotals(doc);

        var invoice = new XElement(
            XName.Get("Invoice", "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"),
            new XAttribute(XNamespace.Xmlns + "cac", Cac),
            new XAttribute(XNamespace.Xmlns + "cbc", Cbc),
            new XAttribute(XNamespace.Xmlns + "ext", Ext),
            new XElement(Cbc + "ProfileID", "reporting:1.0"),
            new XElement(Cbc + "ID", doc.DocNo),
            new XElement(Cbc + "UUID", uuid),
            new XElement(Cbc + "IssueDate", doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            new XElement(Cbc + "IssueTime", issueTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)),
            new XElement(Cbc + "InvoiceTypeCode",
                new XAttribute("name", isStandard ? "0100000" : "0200000"),
                isReturn ? "381" : "388"),
            new XElement(Cbc + "DocumentCurrencyCode", "SAR"),
            new XElement(Cbc + "TaxCurrencyCode", "SAR"));

        if (isReturn && !string.IsNullOrWhiteSpace(doc.OriginalDocNo))
        {
            invoice.Add(new XElement(Cac + "BillingReference",
                new XElement(Cac + "InvoiceDocumentReference",
                    new XElement(Cbc + "ID", doc.OriginalDocNo))));
        }

        invoice.Add(new XElement(Cac + "AdditionalDocumentReference",
            new XElement(Cbc + "ID", "ICV"),
            new XElement(Cbc + "UUID", icv.ToString(CultureInfo.InvariantCulture))));
        invoice.Add(new XElement(Cac + "AdditionalDocumentReference",
            new XElement(Cbc + "ID", "PIH"),
            new XElement(Cac + "Attachment",
                new XElement(Cbc + "EmbeddedDocumentBinaryObject",
                    new XAttribute("mimeCode", "text/plain"),
                    string.IsNullOrWhiteSpace(previousHash) ? FirstPih : previousHash))));

        invoice.Add(SaudiParty("AccountingSupplierParty", seller, includeTaxScheme: true, includeAddress: true));
        // Simplified documents carry no buyer postal address.
        invoice.Add(SaudiParty("AccountingCustomerParty", buyer, includeTaxScheme: isStandard, includeAddress: isStandard));
        invoice.Add(new XElement(Cac + "Delivery",
            new XElement(Cbc + "ActualDeliveryDate",
                doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
        var paymentMeans = SaudiPaymentMeans(doc);
        if (paymentMeans is not null)
            invoice.Add(paymentMeans);

        if (totals.Allowance > 0m)
        {
            invoice.Add(new XElement(Cac + "AllowanceCharge",
                new XElement(Cbc + "ChargeIndicator", "false"),
                new XElement(Cbc + "AllowanceChargeReason", "discount"),
                Amount(Cbc + "Amount", totals.Allowance, "SAR"),
                TaxCategoryElement(totals.DominantRate)));
        }

        invoice.Add(TaxTotalElement(totals, "SAR"));
        invoice.Add(new XElement(Cac + "LegalMonetaryTotal",
            Amount(Cbc + "LineExtensionAmount", totals.LineExtension, "SAR"),
            Amount(Cbc + "TaxExclusiveAmount", totals.TaxExclusive, "SAR"),
            Amount(Cbc + "TaxInclusiveAmount", totals.TaxInclusive, "SAR"),
            Amount(Cbc + "AllowanceTotalAmount", totals.Allowance, "SAR"),
            Amount(Cbc + "PayableAmount", totals.Payable, "SAR")));

        var lineNo = 0;
        foreach (var line in doc.Lines)
        {
            lineNo++;
            invoice.Add(SaudiLine(line, lineNo));
        }

        var xml = Serialize(invoice);
        var hash = ComputeHash(xml);
        var qr = BuildQrPayload(seller, doc, totals, issueTime, hash, null);
        var issues = ValidateSaudi(doc, seller, buyer, totals, isStandard, issueTime);
        return new EinvDocument("SA", uuid, icv, xml, hash, qr, isStandard, issues);
    }

    /// <summary>A Saudi buyer is a business (standard document) when it
    /// carries a valid VAT number or a commercial registration.</summary>
    public static bool IsSaudiBusinessBuyer(EinvParty buyer)
        => IsValidSaudiVat(buyer.VatNumber) || !string.IsNullOrWhiteSpace(buyer.CommercialReg);

    private static XElement? SaudiPaymentMeans(InvDoc doc)
    {
        // Cheque payment has no code in the verified ZATCA subset
        // (cash 10, credit 30, card 48), so the element is omitted
        // rather than stating an unverified code. Credit notes must
        // state the return reason (KSA-10) as the instruction note.
        var code = doc.PaymentMethod switch
        {
            InvPaymentMethod.Cash => "10",
            InvPaymentMethod.Card => "48",
            InvPaymentMethod.Checks => null,
            _ => "30"
        };
        var isReturn = doc.Kind == InvDocKind.SalesReturn;
        if (code is null && !isReturn) return null;
        var means = new XElement(Cac + "PaymentMeans");
        if (code is not null)
            means.Add(new XElement(Cbc + "PaymentMeansCode", code));
        if (isReturn)
        {
            var reason = !string.IsNullOrWhiteSpace(doc.ReturnReasonCode)
                ? doc.ReturnReasonCode.Trim()
                : (doc.Notes ?? string.Empty).Trim();
            if (reason.Length > 0)
                means.Add(new XElement(Cbc + "InstructionNote", reason));
        }
        return means;
    }

    private static XElement SaudiParty(string element, EinvParty party, bool includeTaxScheme, bool includeAddress)
    {
        var p = new XElement(Cac + "Party");
        if (!string.IsNullOrWhiteSpace(party.CommercialReg))
        {
            p.Add(new XElement(Cac + "PartyIdentification",
                new XElement(Cbc + "ID", new XAttribute("schemeID", "CRN"), party.CommercialReg)));
        }
        if (includeAddress)
        {
            p.Add(new XElement(Cac + "PostalAddress",
                new XElement(Cbc + "StreetName", Or(party.Street, "N/A")),
                new XElement(Cbc + "BuildingNumber", Or(party.BuildingNo, "0000")),
                new XElement(Cbc + "CitySubdivisionName", Or(party.District, "N/A")),
                new XElement(Cbc + "CityName", Or(party.City, "N/A")),
                new XElement(Cbc + "PostalZone", Or(party.PostalZone, "00000")),
                new XElement(Cac + "Country",
                    new XElement(Cbc + "IdentificationCode", Or(party.CountryCode, "SA")))));
        }
        if (includeTaxScheme)
        {
            p.Add(new XElement(Cac + "PartyTaxScheme",
                new XElement(Cbc + "CompanyID", party.VatNumber.Trim()),
                new XElement(Cac + "TaxScheme", new XElement(Cbc + "ID", "VAT"))));
        }
        p.Add(new XElement(Cac + "PartyLegalEntity",
            new XElement(Cbc + "RegistrationName", party.Name)));
        return new XElement(Cac + element, p);
    }

    private static XElement SaudiLine(InvLine line, int lineNo)
    {
        var lineExt = Round2(line.LineSubtotal);
        var lineTax = Round2(line.LineTax);
        var item = new XElement(Cac + "Item",
            new XElement(Cbc + "Name", Or(line.Description, line.ItemCode)),
            TaxCategoryElement(line.TaxRate));
        return new XElement(Cac + "InvoiceLine",
            new XElement(Cbc + "ID", lineNo.ToString(CultureInfo.InvariantCulture)),
            new XElement(Cbc + "InvoicedQuantity",
                new XAttribute("unitCode", UnitCode(line.Unit)),
                line.Qty.ToString("0.00", CultureInfo.InvariantCulture)),
            Amount(Cbc + "LineExtensionAmount", lineExt, "SAR"),
            new XElement(Cac + "TaxTotal",
                Amount(Cbc + "TaxAmount", lineTax, "SAR"),
                Amount(Cbc + "RoundingAmount", Round2(lineExt + lineTax), "SAR")),
            item,
            new XElement(Cac + "Price",
                Amount(Cbc + "PriceAmount", Round2(line.UnitPrice), "SAR")));
    }

    // ---------------------------------------------------------------- AE

    /// <summary>
    /// Builds the UAE Peppol PINT-AE invoice (tax invoice 380, or a
    /// credit note for sales returns). The UAE model exchanges invoices
    /// through accredited service providers, so generation ends at a
    /// validated, stored document; there is no direct submission path.
    /// </summary>
    public static EinvDocument BuildUae(
        InvDoc doc, EinvParty seller, EinvParty buyer, string uuid)
    {
        var isReturn = doc.Kind == InvDocKind.SalesReturn;
        var totals = ComputeTotals(doc);
        // UAE Tax Invoice (380) only when the seller is VAT-registered
        // and the document carries taxable UAE VAT supplies; otherwise
        // it is a Commercial Invoice (480). Returns follow the
        // original document's kind through the same test on their
        // lines (a return of taxable supplies stays a tax credit note).
        var isTaxInvoice = IsValidUaeTrn(seller.VatNumber) && doc.Lines.Any(l => l.TaxRate > 0m);
        var rootName = isReturn ? "CreditNote" : "Invoice";
        var rootNs = isReturn
            ? "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"
            : "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";

        var root = new XElement(XName.Get(rootName, rootNs),
            new XAttribute(XNamespace.Xmlns + "cac", Cac),
            new XAttribute(XNamespace.Xmlns + "cbc", Cbc),
            new XElement(Cbc + "CustomizationID", "urn:peppol:pint:billing-1@ae-1"),
            new XElement(Cbc + "ProfileID", "urn:peppol:bis:billing"),
            new XElement(Cbc + "ID", doc.DocNo),
            new XElement(Cbc + "IssueDate", doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

        if (isReturn)
        {
            root.Add(new XElement(Cbc + "CreditNoteTypeCode", "381"));
            if (!string.IsNullOrWhiteSpace(doc.OriginalDocNo))
            {
                root.Add(new XElement(Cac + "BillingReference",
                    new XElement(Cac + "InvoiceDocumentReference",
                        new XElement(Cbc + "ID", doc.OriginalDocNo))));
            }
        }
        else
        {
            root.Add(new XElement(Cbc + "InvoiceTypeCode", isTaxInvoice ? "380" : "480"));
        }

        root.Add(new XElement(Cbc + "DocumentCurrencyCode", "AED"));
        root.Add(new XElement(Cbc + "DueDate",
            (doc.DueDate ?? doc.DocDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        // UAE transaction type code (BTAE-02): eight scenario flags;
        // all zero for an ordinary domestic supply.
        root.Add(new XElement(Cac + "AdditionalDocumentReference",
            new XElement(Cbc + "ID", "BTAE-02"),
            new XElement(Cbc + "UUID", "00000000")));

        root.Add(UaeParty("AccountingSupplierParty", seller, isSeller: true, isTaxInvoice));
        root.Add(UaeParty("AccountingCustomerParty", buyer, isSeller: false, isTaxInvoice));
        root.Add(new XElement(Cac + "PaymentMeans",
            new XElement(Cbc + "PaymentMeansCode", PaymentMeansCode(doc.PaymentMethod))));

        if (totals.Allowance > 0m)
        {
            root.Add(new XElement(Cac + "AllowanceCharge",
                new XElement(Cbc + "ChargeIndicator", "false"),
                new XElement(Cbc + "AllowanceChargeReason", "discount"),
                Amount(Cbc + "Amount", totals.Allowance, "AED"),
                TaxCategoryElement(totals.DominantRate)));
        }

        root.Add(TaxTotalElement(totals, "AED"));
        root.Add(new XElement(Cac + "LegalMonetaryTotal",
            Amount(Cbc + "LineExtensionAmount", totals.LineExtension, "AED"),
            Amount(Cbc + "TaxExclusiveAmount", totals.TaxExclusive, "AED"),
            Amount(Cbc + "TaxInclusiveAmount", totals.TaxInclusive, "AED"),
            Amount(Cbc + "AllowanceTotalAmount", totals.Allowance, "AED"),
            Amount(Cbc + "PayableAmount", totals.Payable, "AED")));

        var lineNo = 0;
        foreach (var line in doc.Lines)
        {
            lineNo++;
            root.Add(UaeLine(line, lineNo, isReturn));
        }

        var xml = Serialize(root);
        var hash = ComputeHash(xml);
        var issues = ValidateUae(doc, seller, buyer, totals, isTaxInvoice);
        return new EinvDocument("AE", uuid, 0, xml, hash, string.Empty, isTaxInvoice, issues);
    }

    /// <summary>The UAE 10-digit TIN: the first 10 digits of a valid
    /// TRN, else a 10-digit commercial registration, else empty.</summary>
    private static string UaeTin(EinvParty party)
    {
        var trn = party.VatNumber.Trim();
        if (IsValidUaeTrn(trn)) return trn[..10];
        var reg = party.CommercialReg.Trim();
        return reg.Length == 10 && reg.All(char.IsDigit) ? reg : string.Empty;
    }

    private static XElement UaeParty(string element, EinvParty party, bool isSeller, bool isTaxInvoice)
    {
        var trn = party.VatNumber.Trim();
        var tin = UaeTin(party);
        // Peppol participant id = scheme 0235 + 10-digit TIN; a buyer
        // without one uses the predefined not-onboarded endpoint.
        var endpoint = tin.Length == 10 ? tin : (isSeller ? string.Empty : "9900000098");
        var p = new XElement(Cac + "Party",
            new XElement(Cbc + "EndpointID", new XAttribute("schemeID", "0235"), endpoint),
            new XElement(Cac + "PartyName", new XElement(Cbc + "Name", party.Name)),
            new XElement(Cac + "PostalAddress",
                new XElement(Cbc + "StreetName", Or(party.Street, "N/A")),
                new XElement(Cbc + "CityName", Or(party.City, "N/A")),
                new XElement(Cbc + "CountrySubentity", Or(party.District, "N/A")),
                new XElement(Cac + "Country",
                    new XElement(Cbc + "IdentificationCode", Or(party.CountryCode, "AE")))));
        if (isTaxInvoice && IsValidUaeTrn(trn))
        {
            p.Add(new XElement(Cac + "PartyTaxScheme",
                new XElement(Cbc + "CompanyID", trn),
                new XElement(Cac + "TaxScheme", new XElement(Cbc + "ID", "VAT"))));
        }
        p.Add(new XElement(Cac + "PartyLegalEntity",
            new XElement(Cbc + "RegistrationName", party.Name)));
        return new XElement(Cac + element, p);
    }

    private static XElement UaeLine(InvLine line, int lineNo, bool isReturn)
    {
        var lineExt = Round2(line.LineSubtotal);
        var lineTax = Round2(line.LineTax);
        var element = isReturn ? "CreditNoteLine" : "InvoiceLine";
        var qtyElement = isReturn ? "CreditedQuantity" : "InvoicedQuantity";
        return new XElement(Cac + element,
            new XElement(Cbc + "ID", lineNo.ToString(CultureInfo.InvariantCulture)),
            new XElement(Cbc + qtyElement,
                new XAttribute("unitCode", UnitCode(line.Unit)),
                line.Qty.ToString("0.00", CultureInfo.InvariantCulture)),
            Amount(Cbc + "LineExtensionAmount", lineExt, "AED"),
            new XElement(Cac + "TaxTotal",
                Amount(Cbc + "TaxAmount", lineTax, "AED")),
            new XElement(Cac + "Item",
                new XElement(Cbc + "Name", Or(line.Description, line.ItemCode)),
                TaxCategoryElement(line.TaxRate)),
            new XElement(Cac + "Price",
                Amount(Cbc + "PriceAmount", Round2(line.UnitPrice), "AED")));
    }

    // ------------------------------------------------------------- totals

    private sealed record Totals(
        decimal LineExtension, decimal Allowance, decimal TaxExclusive,
        decimal TaxAmount, decimal TaxInclusive, decimal Payable,
        decimal DominantRate, IReadOnlyList<(decimal Rate, decimal Taxable, decimal Tax)> Subtotals);

    private static Totals ComputeTotals(InvDoc doc)
    {
        var lineExtension = Round2(doc.Lines.Sum(l => Round2(l.LineSubtotal)));
        var allowance = Round2(doc.LinesDiscountAmount);
        var taxExclusive = Round2(lineExtension - allowance);
        var subtotals = doc.Lines
            .GroupBy(l => l.TaxRate)
            .Select(g => (Rate: g.Key,
                Taxable: Round2(g.Sum(l => Round2(l.LineSubtotal))),
                Tax: Round2(g.Sum(l => Round2(l.LineTax)))))
            .OrderBy(s => s.Rate)
            .ToList();
        // A header discount reduces the taxable base of the dominant
        // rate so the subtotals still reconcile to the document totals.
        var dominant = subtotals.OrderByDescending(s => s.Taxable).FirstOrDefault();
        if (allowance > 0m && subtotals.Count > 0)
        {
            var idx = subtotals.FindIndex(s => s.Rate == dominant.Rate);
            var s = subtotals[idx];
            var taxable = Round2(s.Taxable - allowance);
            subtotals[idx] = (s.Rate, taxable, Round2(taxable * s.Rate / 100m));
        }
        var taxAmount = Round2(subtotals.Sum(s => s.Tax));
        var taxInclusive = Round2(taxExclusive + taxAmount);
        return new Totals(lineExtension, allowance, taxExclusive, taxAmount,
            taxInclusive, taxInclusive, dominant.Rate, subtotals);
    }

    private static XElement TaxTotalElement(Totals totals, string currency)
    {
        var taxTotal = new XElement(Cac + "TaxTotal",
            Amount(Cbc + "TaxAmount", totals.TaxAmount, currency));
        foreach (var s in totals.Subtotals)
        {
            taxTotal.Add(new XElement(Cac + "TaxSubtotal",
                Amount(Cbc + "TaxableAmount", s.Taxable, currency),
                Amount(Cbc + "TaxAmount", s.Tax, currency),
                TaxCategoryElement(s.Rate)));
        }
        return taxTotal;
    }

    private static XElement TaxCategoryElement(decimal rate)
        => new(Cac + "TaxCategory",
            new XElement(Cbc + "ID", rate > 0m ? "S" : "Z"),
            new XElement(Cbc + "Percent", rate.ToString("0.00", CultureInfo.InvariantCulture)),
            new XElement(Cac + "TaxScheme", new XElement(Cbc + "ID", "VAT")));

    // ---------------------------------------------------------- validation

    private static List<EinvIssue> ValidateSaudi(
        InvDoc doc, EinvParty seller, EinvParty buyer, Totals totals, bool isStandard, DateTime issueTime)
    {
        var issues = new List<EinvIssue>();
        if (!IsValidSaudiVat(seller.VatNumber))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceSellerVatInvalid, "seller VAT"));
        if (string.IsNullOrWhiteSpace(seller.CommercialReg))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed,
                "seller commercial registration (BT-29) is required"));
        ValidateSaudiAddress(seller, "seller", issues);
        if (!string.IsNullOrWhiteSpace(buyer.VatNumber) && !IsValidSaudiVat(buyer.VatNumber))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceBuyerVatInvalid, "buyer VAT"));
        if (isStandard)
        {
            if (string.IsNullOrWhiteSpace(buyer.Name))
                issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed, "buyer name is required"));
            if (string.IsNullOrWhiteSpace(buyer.Street) || string.IsNullOrWhiteSpace(buyer.City))
                issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed,
                    "standard buyer street and city are required"));
            if (string.Equals(buyer.CountryCode, "SA", StringComparison.OrdinalIgnoreCase))
                ValidateSaudiAddress(buyer, "buyer", issues);
        }
        if (doc.DocDate.Date > issueTime.Date)
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed,
                "issue date must not be after the current date"));
        if (doc.Kind == InvDocKind.SalesReturn)
        {
            if (string.IsNullOrWhiteSpace(doc.OriginalDocNo))
                issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed,
                    "credit note must reference the original invoice"));
            if (string.IsNullOrWhiteSpace(doc.ReturnReasonCode) && string.IsNullOrWhiteSpace(doc.Notes))
                issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed,
                    "credit note reason (KSA-10) is required"));
        }
        // Zero-rated / exempt / out-of-scope Saudi lines need a
        // VATEX-SA exemption reason code; the exact code mapping is
        // unverified from primary sources, so such lines are refused
        // with this detail instead of emitting an invented code.
        if (doc.Lines.Any(l => l.TaxRate <= 0m))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed,
                "zero-rated Saudi lines require a VATEX-SA exemption reason mapping"));
        ValidateCommon(doc, totals, issues);
        return issues;
    }

    private static void ValidateSaudiAddress(EinvParty party, string who, List<EinvIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(party.Street)
            || string.IsNullOrWhiteSpace(party.District)
            || string.IsNullOrWhiteSpace(party.City))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed,
                $"{who} street, district and city are required"));
        if (party.BuildingNo.Trim().Length != 4 || !party.BuildingNo.Trim().All(char.IsDigit))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed,
                $"{who} building number must be 4 digits"));
        if (party.PostalZone.Trim().Length != 5 || !party.PostalZone.Trim().All(char.IsDigit))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed,
                $"{who} postal code must be 5 digits"));
    }

    private static List<EinvIssue> ValidateUae(
        InvDoc doc, EinvParty seller, EinvParty buyer, Totals totals, bool isTaxInvoice)
    {
        var issues = new List<EinvIssue>();
        if (isTaxInvoice)
        {
            if (!IsValidUaeTrn(seller.VatNumber))
                issues.Add(new EinvIssue(ErrorCodes.EinvoiceSellerVatInvalid, "seller TRN"));
        }
        else if (UaeTin(seller).Length != 10)
        {
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceSellerVatInvalid,
                "seller TIN (10 digits) is required for a commercial invoice"));
        }
        if (!string.IsNullOrWhiteSpace(buyer.VatNumber) && !IsValidUaeTrn(buyer.VatNumber))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceBuyerVatInvalid, "buyer TRN"));
        if (string.IsNullOrWhiteSpace(seller.Name))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed, "seller legal name is required"));
        if (string.IsNullOrWhiteSpace(buyer.Name))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed, "buyer name is required"));
        if (doc.Kind == InvDocKind.SalesReturn && string.IsNullOrWhiteSpace(doc.OriginalDocNo))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed,
                "credit note must reference the original invoice"));
        ValidateCommon(doc, totals, issues);
        return issues;
    }

    private static void ValidateCommon(InvDoc doc, Totals totals, List<EinvIssue> issues)
    {
        if (doc.Lines.Count == 0)
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed, "invoice has no lines"));
        if (doc.Lines.Any(l => l.Qty <= 0m))
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceValidationFailed, "line quantity must be positive"));
        if (Math.Abs(totals.Payable - Round2(doc.StoredGrandTotal ?? 0m)) > 0.01m
            || Math.Abs(totals.TaxAmount - Round2(doc.StoredTaxAmount ?? 0m)) > 0.01m)
        {
            issues.Add(new EinvIssue(ErrorCodes.EinvoiceTotalsMismatch,
                $"generated payable {totals.Payable:0.00} / tax {totals.TaxAmount:0.00} vs stored {doc.StoredGrandTotal:0.00} / {doc.StoredTaxAmount:0.00}"));
        }
    }

    /// <summary>Saudi VAT numbers are 15 digits starting and ending with 3.</summary>
    public static bool IsValidSaudiVat(string? vat)
    {
        var v = (vat ?? string.Empty).Trim();
        return v.Length == 15 && v.All(char.IsDigit) && v[0] == '3' && v[^1] == '3';
    }

    /// <summary>UAE tax registration numbers are 15 digits.</summary>
    public static bool IsValidUaeTrn(string? trn)
    {
        var v = (trn ?? string.Empty).Trim();
        return v.Length == 15 && v.All(char.IsDigit);
    }

    // --------------------------------------------------------- hash and QR

    /// <summary>
    /// ZATCA invoice hash: SHA-256 (base64) of the C14N-1.1
    /// canonicalized invoice with the signature extensions, the
    /// signature element and the QR reference removed.
    /// </summary>
    public static string ComputeHash(string xml)
    {
        var doc = new XmlDocument { PreserveWhitespace = false };
        doc.LoadXml(xml);
        RemoveHashExclusions(doc);
        var canonical = Canonicalize(doc);
        return Convert.ToBase64String(SHA256.HashData(canonical));
    }

    private static void RemoveHashExclusions(XmlDocument doc)
    {
        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("ext", Ext.NamespaceName);
        ns.AddNamespace("cac", Cac.NamespaceName);
        ns.AddNamespace("cbc", Cbc.NamespaceName);
        ns.AddNamespace("ds", "http://www.w3.org/2000/09/xmldsig#");
        foreach (var xpath in new[]
                 {
                     "//ext:UBLExtensions",
                     "//cac:Signature",
                     "//cac:AdditionalDocumentReference[cbc:ID='QR']"
                 })
        {
            var nodes = doc.SelectNodes(xpath, ns);
            if (nodes is null) continue;
            foreach (XmlNode node in nodes.Cast<XmlNode>().ToList())
                node.ParentNode?.RemoveChild(node);
        }
    }

    private static byte[] Canonicalize(XmlNode node)
    {
        // C14N 1.0 and 1.1 produce identical bytes for the generated
        // documents (no xml:id attributes, namespaces declared on the
        // root), so the BCL C14N transform computes the ZATCA digest.
        // The transform takes a document, so a subtree is wrapped in
        // one first (its own namespace declarations ride along).
        var transform = new XmlDsigC14NTransform();
        if (node is XmlDocument document)
        {
            transform.LoadInput(document);
        }
        else
        {
            var wrapper = new XmlDocument();
            wrapper.AppendChild(wrapper.ImportNode(node, true));
            transform.LoadInput(wrapper);
        }
        using var stream = (Stream)transform.GetOutput(typeof(Stream));
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// ZATCA QR payload: TLV tags 1-5 (seller, VAT, timestamp, total
    /// with VAT, VAT amount), plus tags 6-9 (hash, signature, public
    /// key, certificate signature) when a signature is supplied.
    /// </summary>
    public static string BuildQrPayload(
        EinvParty seller, InvDoc doc, decimal totalWithVat, decimal vatAmount,
        DateTime issueTime, string hash, (string Signature, string PublicKey, string CertSignature)? signature,
        bool simplified = false)
    {
        using var ms = new MemoryStream();
        void Tlv(byte tag, byte[] value)
        {
            ms.WriteByte(tag);
            ms.WriteByte((byte)value.Length);
            ms.Write(value, 0, value.Length);
        }
        Tlv(1, Encoding.UTF8.GetBytes(seller.Name));
        Tlv(2, Encoding.UTF8.GetBytes(seller.VatNumber.Trim()));
        Tlv(3, Encoding.UTF8.GetBytes(
            issueTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)));
        Tlv(4, Encoding.ASCII.GetBytes(totalWithVat.ToString("0.00", CultureInfo.InvariantCulture)));
        Tlv(5, Encoding.ASCII.GetBytes(vatAmount.ToString("0.00", CultureInfo.InvariantCulture)));
        if (signature is { } sig)
        {
            Tlv(6, Convert.FromBase64String(hash));
            Tlv(7, Convert.FromBase64String(sig.Signature));
            Tlv(8, Convert.FromBase64String(sig.PublicKey));
            // Tag 9 (the CA signature over the stamp public key) is
            // carried by simplified documents only.
            if (simplified)
                Tlv(9, Convert.FromBase64String(sig.CertSignature));
        }
        return Convert.ToBase64String(ms.ToArray());
    }

    private static string BuildQrPayload(
        EinvParty seller, InvDoc doc, Totals totals, DateTime issueTime, string hash,
        (string, string, string)? signature)
        => BuildQrPayload(seller, doc, totals.Payable, totals.TaxAmount, issueTime, hash, signature);

    // ------------------------------------------------------------- signing

    /// <summary>
    /// Signs the invoice hash with an ECDSA secp256k1 certificate and
    /// returns the signed XML plus the QR phase-2 values. Throws
    /// <see cref="ErrorCodes.EinvoiceSigningUnavailable"/> when the
    /// platform cannot create a secp256k1 signer.
    /// </summary>
    public static (string SignedXml, string Signature, string PublicKey, string CertSignature)
        SignSaudi(string xml, string hash, X509Certificate2 certificate)
    {
        using var ecdsa = certificate.GetECDsaPrivateKey()
            ?? throw new AppError(ErrorCodes.EinvoiceSigningUnavailable,
                "No e-invoice signing certificate is configured.");

        var doc = new XmlDocument { PreserveWhitespace = false };
        doc.LoadXml(xml);
        var signingTime = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        var certDigest = Convert.ToBase64String(SHA256.HashData(certificate.RawData));
        var serial = System.Numerics.BigInteger.Parse(
            "0" + certificate.SerialNumber, NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            .ToString(CultureInfo.InvariantCulture);

        var signedProperties = $"""
            <xades:SignedProperties xmlns:xades="http://uri.etsi.org/01903/v1.3.2#" Id="xadesSignedProperties"><xades:SignedSignatureProperties><xades:SigningTime>{signingTime}</xades:SigningTime><xades:SigningCertificate><xades:Cert><xades:CertDigest><ds:DigestMethod xmlns:ds="http://www.w3.org/2000/09/xmldsig#" Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/><ds:DigestValue xmlns:ds="http://www.w3.org/2000/09/xmldsig#">{certDigest}</ds:DigestValue></xades:CertDigest><xades:IssuerSerial><ds:X509IssuerName xmlns:ds="http://www.w3.org/2000/09/xmldsig#">{EscapeXml(certificate.Issuer)}</ds:X509IssuerName><ds:X509SerialNumber xmlns:ds="http://www.w3.org/2000/09/xmldsig#">{serial}</ds:X509SerialNumber></xades:IssuerSerial></xades:Cert></xades:SigningCertificate></xades:SignedSignatureProperties><xades:SignedDataObjectProperties><xades:DataObjectFormat ObjectReference="#invoiceSignedData"><xades:MimeType>text/xml</xades:MimeType></xades:DataObjectFormat></xades:SignedDataObjectProperties></xades:SignedProperties>
            """;
        var propsDoc = new XmlDocument();
        propsDoc.LoadXml(signedProperties);
        var propsHash = Convert.ToBase64String(SHA256.HashData(Canonicalize(propsDoc.DocumentElement!)));

        var signedInfo = $"""
            <ds:SignedInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#"><ds:CanonicalizationMethod Algorithm="http://www.w3.org/2006/12/xml-c14n11"/><ds:SignatureMethod Algorithm="http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha256"/><ds:Reference Id="invoiceSignedData" URI=""><ds:Transforms><ds:Transform Algorithm="http://www.w3.org/TR/1999/REC-xpath-19991116"><ds:XPath>not(//ancestor-or-self::ext:UBLExtensions)</ds:XPath></ds:Transform><ds:Transform Algorithm="http://www.w3.org/TR/1999/REC-xpath-19991116"><ds:XPath>not(//ancestor-or-self::cac:Signature)</ds:XPath></ds:Transform><ds:Transform Algorithm="http://www.w3.org/TR/1999/REC-xpath-19991116"><ds:XPath>not(//ancestor-or-self::cac:AdditionalDocumentReference[cbc:ID='QR'])</ds:XPath></ds:Transform><ds:Transform Algorithm="http://www.w3.org/2006/12/xml-c14n11"/></ds:Transforms><ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/><ds:DigestValue>{hash}</ds:DigestValue></ds:Reference><ds:Reference Type="http://uri.etsi.org/01903#SignedProperties" URI="#xadesSignedProperties"><ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/><ds:DigestValue>{propsHash}</ds:DigestValue></ds:Reference></ds:SignedInfo>
            """;
        var infoDoc = new XmlDocument();
        infoDoc.LoadXml(signedInfo);
        var signatureBytes = ecdsa.SignData(Canonicalize(infoDoc.DocumentElement!), HashAlgorithmName.SHA256);
        var signature = Convert.ToBase64String(signatureBytes);
        var publicKey = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var certSignature = ExtractCertSignature(certificate);

        var signatureXml = $"""
            <ds:Signature xmlns:ds="http://www.w3.org/2000/09/xmldsig#" Id="signature">{signedInfo}<ds:SignatureValue>{signature}</ds:SignatureValue><ds:KeyInfo><ds:X509Data><ds:X509Certificate>{Convert.ToBase64String(certificate.RawData)}</ds:X509Certificate></ds:X509Data></ds:KeyInfo><ds:Object><xades:QualifyingProperties xmlns:xades="http://uri.etsi.org/01903/v1.3.2#" Target="signature">{signedProperties}</xades:QualifyingProperties></ds:Object></ds:Signature>
            """;

        var extensions = doc.CreateElement("ext", "UBLExtensions", Ext.NamespaceName);
        var extension = doc.CreateElement("ext", "UBLExtension", Ext.NamespaceName);
        var content = doc.CreateElement("ext", "ExtensionContent", Ext.NamespaceName);
        var sigDoc = new XmlDocument();
        sigDoc.LoadXml(signatureXml);
        content.AppendChild(doc.ImportNode(sigDoc.DocumentElement!, true));
        extension.AppendChild(content);
        extensions.AppendChild(extension);
        doc.DocumentElement!.PrependChild(extensions);

        using var sw = new StringWriter();
        using var xw = XmlWriter.Create(sw, new XmlWriterSettings { Indent = false, OmitXmlDeclaration = false, Encoding = new UTF8Encoding(false) });
        doc.Save(xw);
        xw.Flush();
        return (sw.ToString(), signature, publicKey, certSignature);
    }

    /// <summary>The certificate's signature value (QR tag 9): the
    /// BIT STRING after the TBS certificate and signature algorithm
    /// in the DER encoding — not the whole certificate.</summary>
    private static string ExtractCertSignature(X509Certificate2 certificate)
    {
        try
        {
            var reader = new System.Formats.Asn1.AsnReader(
                certificate.RawData, System.Formats.Asn1.AsnEncodingRules.DER);
            var cert = reader.ReadSequence();
            cert.ReadEncodedValue(); // tbsCertificate
            cert.ReadEncodedValue(); // signatureAlgorithm
            var signature = cert.ReadBitString(out _);
            return Convert.ToBase64String(signature);
        }
        catch (System.Formats.Asn1.AsnContentException ex)
        {
            throw new AppError(ErrorCodes.EinvoiceSigningUnavailable,
                "No e-invoice signing certificate is configured.", ex);
        }
    }

    /// <summary>Adds the QR additional-document-reference to a signed
    /// invoice (the reference is excluded from the invoice hash).</summary>
    public static string AddQrReference(string xml, string qrPayload)
    {
        var doc = XDocument.Parse(xml);
        var root = doc.Root!;
        var qr = new XElement(Cac + "AdditionalDocumentReference",
            new XElement(Cbc + "ID", "QR"),
            new XElement(Cac + "Attachment",
                new XElement(Cbc + "EmbeddedDocumentBinaryObject",
                    new XAttribute("mimeCode", "text/plain"), qrPayload)));
        var firstParty = root.Elements().FirstOrDefault(e => e.Name == Cac + "AccountingSupplierParty");
        if (firstParty is null) root.Add(qr);
        else firstParty.AddBeforeSelf(qr);
        return Serialize(root);
    }

    // -------------------------------------------------------------- helpers

    private static string Serialize(XElement root)
    {
        var doc = new XDocument(new XDeclaration("1.0", "UTF-8", null), root);
        using var sw = new StringWriter();
        using var xw = XmlWriter.Create(sw, new XmlWriterSettings { Indent = false, Encoding = new UTF8Encoding(false) });
        doc.Save(xw);
        xw.Flush();
        return sw.ToString();
    }

    private static XElement Amount(XName name, decimal value, string currency)
        => new(name, new XAttribute("currencyID", currency),
            value.ToString("0.00", CultureInfo.InvariantCulture));

    private static decimal Round2(decimal value)
        => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string Or(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string EscapeXml(string value)
        => value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string PaymentMeansCode(InvPaymentMethod method) => method switch
    {
        InvPaymentMethod.Cash => "10",
        InvPaymentMethod.Checks => "20",
        InvPaymentMethod.Card => "48",
        _ => "30"
    };

    private static string UnitCode(string? unit)
    {
        var u = (unit ?? string.Empty).Trim().ToLowerInvariant();
        return u switch
        {
            "kg" or "kilogram" => "KGM",
            "g" or "gram" => "GRM",
            "l" or "liter" or "litre" => "LTR",
            "m" or "meter" or "metre" => "MTR",
            "box" => "BX",
            "hour" or "hr" => "HUR",
            _ => "C62"
        };
    }
}
