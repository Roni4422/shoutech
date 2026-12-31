using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// PostgreSQL flag-type guard (shared-critical audit 2026-12-23):
/// on PostgreSQL most flag columns are BOOLEAN, but a legacy set
/// (sales/purchase documents, warehouses, item classes/groups,
/// customers, suppliers, ...) keeps INTEGER flags, while SQLite
/// flags are INTEGER everywhere. A predicate written for the wrong
/// type (is_deleted = FALSE against an INTEGER column, or
/// COALESCE(is_withholding, 0) against BOOLEAN) throws at runtime
/// on PostgreSQL only, so SQLite testing never sees it. This guard
/// parses the shipped PostgreSQL schema from dba/mig, scans app/src
/// SQL for flag predicates/assignments/COALESCE defaults whose
/// literal kind disagrees with a table named in the surrounding
/// statement, and fails on any candidate that is not on the
/// reviewed allowlist below (SQLite-only branches and window
/// context naming an unrelated table). New code must either use
/// the schema-true literal for its table or be reviewed onto the
/// allowlist with a reason.
/// </summary>
public sealed class PgSqlT
{
    // Reviewed false positives: "relative/path.cs|normalized line".
    // Each entry is a SQLite-only branch, a generic helper whose
    // callers are all one type, or window context naming a table
    // the predicate does not apply to. Verified 2026-12-23.
    private static readonly HashSet<string> Allowlist = new(StringComparer.Ordinal)
    {
        "app/SvcApp/CardStore.cs|WHERE company_id=$c AND order_no=$no AND is_deleted=0",
        "app/SvcApp/ClsRepo.cs|? \"is_deleted = FALSE\"",
        "app/SvcApp/ClsRepo.cs|AND is_deleted = 0;",
        "app/SvcApp/ClsRepo.cs|SET is_deleted = 1,",
        "app/SvcApp/DocBinSvc.cs|: $\"UPDATE {table} SET is_deleted=0, deleted_at=NULL, deleted_by=NULL WHERE doc_id=$id AND is_deleted=1;\");",
        "app/SvcApp/DocBinSvc.cs|? $\"UPDATE {table} SET is_deleted=1, deleted_at=$at, deleted_by=$by WHERE doc_id=$id AND is_deleted=0;\"",
        "app/SvcApp/GroupPromotionRepo.cs|var groupNotDeleted = \"COALESCE(is_deleted, 0) = 0\"; // item_groups.is_deleted is INTEGER on both providers",
        "app/SvcApp/GroupPromotionRepo.cs|var notDeleted = DatabaseRuntime.IsPostgreSql() ? \"is_deleted = FALSE\" : \"COALESCE(is_deleted, 0) = 0\";",
        "app/SvcApp/Inventory.cs|+ (SELECT COUNT(*) FROM items WHERE company_id = $co AND class_code = $code AND COALESCE(is_deleted, FALSE) = FALSE)",
        "app/SvcApp/Inventory.cs|+ (SELECT COUNT(*) FROM items WHERE company_id = $co AND group_code = $code AND COALESCE(is_deleted, FALSE) = FALSE)",
        "app/SvcApp/Inventory.cs|AND COALESCE(is_deleted, 0) = 0;\";",
        "app/SvcApp/Inventory.cs|AND is_deleted = 0;\";",
        "app/SvcApp/Inventory.cs|SELECT (SELECT COUNT(*) FROM item_groups WHERE company_id = $co AND kind = 'class' AND CAST(parent_code AS TEXT) = $code AND COALESCE(is_deleted, 0) = 0)",
        "app/SvcApp/Inventory.cs|SELECT (SELECT COUNT(*) FROM item_groups WHERE company_id = $co AND kind = 'itemsGroup' AND CAST(parent_code AS TEXT) = $code AND COALESCE(is_deleted, 0) = 0)",
        "app/SvcApp/Inventory.cs|SET is_deleted = 1,",
        "app/SvcApp/Inventory.cs|command.CommandText = \"UPDATE items SET name=$name, short_name=$short_name, search_name=$search_name, alt_code=$alt_code, old_code=$old_code, supplier_code=$supplier_code, customer_code=$customer_code, manufacturer_code=$manufacturer_code, hs_code=$hs_code, gtin=$gtin, sku_external=$sku_external, pos_name=$pos_name, group_code=$group_code, class_code=$class_code, sub_class=$sub_class, brand=$brand, model=$model, color=$color, size_spec=$size_spec, grade=$grade, class1=$class1, class2=$class2, class3=$class3, class4=$class4, class5=$class5, product_line=$product_line, abc_class=$abc_class, season=$season, item_type=$item_type, status=$status, lifecycle_status=$lifecycle_status, make_or_buy=$make_or_buy, stock_stage=$stock_stage, is_stocked=$is_stocked, is_purchased=$is_purchased, is_sold=$is_sold, is_produced=$is_produced, is_service=$is_service, weight_net=$weight_net, weight_gross=$weight_gross, weight_unit=$weight_unit, volume=$volume, volume_unit=$volume_unit, length=$length, width=$width, height=$height, dim_unit=$dim_unit, area=$area, area_unit=$area_unit, pack_qty=$pack_qty, units_per_parcel=$units_per_parcel, origin_country=$origin_country, manufacturer=$manufacturer, brand_owner=$brand_owner, source=$source, warranty_months=$warranty_months, catalogue_ref=$catalogue_ref, web_url=$web_url, tags=$tags, unit1=$unit1, unit1_factor=$unit1_factor, unit1_barcode=$unit1_barcode, unit2=$unit2, unit2_factor=$unit2_factor, unit2_barcode=$unit2_barcode, unit3=$unit3, unit3_factor=$unit3_factor, unit3_barcode=$unit3_barcode, unit4=$unit4, unit4_factor=$unit4_factor, unit4_barcode=$unit4_barcode, unit5=$unit5, unit5_factor=$unit5_factor, unit5_barcode=$unit5_barcode, default_unit=$default_unit, purchase_unit=$purchase_unit, sales_unit=$sales_unit, cost_method=$cost_method, cost=$cost, standard_cost=$standard_cost, cost_currency=$cost_currency, overhead_pct=$overhead_pct, landed_cost=$landed_cost, price_wholesale=$price_wholesale, price_special=$price_special, price_list=$price_list, price_currency=$price_currency, margin_target_pct=$margin_target_pct, discount_max_pct=$discount_max_pct, allow_invoice_disc=$allow_invoice_disc, price_includes_tax=$price_includes_tax, min_qty=$min_qty, max_qty=$max_qty, reorder_qty=$reorder_qty, safety_stock=$safety_stock, default_warehouse=$default_warehouse, shelf_bin=$shelf_bin, lead_time_days=$lead_time_days, lot_size=$lot_size, order_multiple=$order_multiple, economic_order_qty=$economic_order_qty, replenishment_method=$replenishment_method, has_expiry=$has_expiry, shelf_life_days=$shelf_life_days, alert_before_expiry_days=$alert_before_expiry_days, has_serial=$has_serial, has_batch=$has_batch, has_lot=$has_lot, track_location=$track_location, quality_check_required=$quality_check_required, is_taxable=$is_taxable, tax_rate=$tax_rate, tax_code=$tax_code, tax_account=$tax_account, tax_type=$tax_type, is_zero_rated=$is_zero_rated, acc_inventory=$acc_inventory, acc_sales=$acc_sales, acc_sales_return=$acc_sales_return, acc_cogs=$acc_cogs, acc_purchase=$acc_purchase, acc_purchase_return=$acc_purchase_return, acc_expense=$acc_expense, acc_wip=$acc_wip, allow_sale=$allow_sale, allow_purchase=$allow_purchase, allow_return=$allow_return, allow_negative=$allow_negative, commission_pct=$commission_pct, bonus_qty=$bonus_qty, bonus_item_code=$bonus_item_code, min_sale_qty=$min_sale_qty, max_sale_qty=$max_sale_qty, sales_blocked=$sales_blocked, image_path=$image_path, image_path2=$image_path2, attachment_path=$attachment_path, description=$description, notes=$notes, internal_notes=$internal_notes, spec_sheet=$spec_sheet, label_text=$label_text, units_json=$units_json, prices_json=$prices_json, attributes_json=$attributes_json, is_deleted=$is_deleted, updated_by=$updated_by, price_cost=$price_cost, unit1_default_use=$unit1_default_use, unit2_default_use=$unit2_default_use, unit3_default_use=$unit3_default_use, unit4_default_use=$unit4_default_use, unit5_default_use=$unit5_default_use, image_data=$image_data, image_mime=$image_mime, updated_at=CURRENT_TIMESTAMP WHERE company_id=$company AND item_id=$id AND is_deleted=FALSE\";",
        "app/SvcApp/Inventory.cs|const string activeGroupPredicate = \"COALESCE(is_deleted, 0) = 0\";",
        "app/SvcApp/Inventory.cs|lookup.CommandText = \"SELECT group_code, kind FROM item_groups WHERE company_id = $co AND group_id = $id AND COALESCE(is_deleted, 0) = 0\";",
        "app/SvcApp/MatGroupRepo.cs|AND COALESCE(g.is_deleted, 0) = 0",
        "app/SvcApp/MatGroupRepo.cs|AND COALESCE(is_deleted, 0) = 0",
        "app/SvcApp/MatGroupRepo.cs|AND COALESCE(is_deleted, 0) = 0;",
        "app/SvcApp/MatGroupRepo.cs|AND COALESCE(w.is_deleted, 0) = 0",
        "app/SvcApp/MatGroupRepo.cs|AND g.kind = 'itemsGroup' AND COALESCE(g.is_deleted, 0) = 0",
        "app/SvcApp/PosPosting.cs|var notDeleted = DatabaseRuntime.IsPostgreSql() ? \"t.is_deleted = false\" : \"t.is_deleted = 0\";",
        "app/SvcApp/PosTermRepo.cs|AND u.is_active = 1 AND u.is_deleted = 0;",
        "app/SvcApp/PtyLgS.cs|var deletedPredicate = \"is_deleted = 0\";",
        // installments.is_deleted is BOOLEAN; the window also names
        // the integer-flagged document tables the plan lookup joins.
        "app/SvcApp/PtyLgS.cs|var planDeleted = DatabaseRuntime.IsPostgreSql() ? \"i.is_deleted = FALSE\" : \"i.is_deleted = 0\";",
        "app/SvcApp/Rpt.cs|AND COALESCE(g.is_deleted, 0) = 0",
        "app/SvcApp/Rpt.cs|AND COALESCE(gg.is_deleted, 0) = 0)",
        "app/SvcApp/Rpt.cs|AND a.is_deleted = 0",
        "app/SvcApp/Rpt.cs|AND g.kind = 'itemsGroup' AND COALESCE(g.is_deleted, 0) = 0",
        "app/SvcApp/Rpt.cs|sql = sql.Replace(\"CAST(s.is_deleted AS TEXT) IN ('0', 'false')\", \"s.is_deleted = FALSE\", StringComparison.Ordinal);",
        "app/SvcApp/Rpt.cs|sql = sql.Replace(\"CAST(sm.is_deleted AS TEXT) IN ('0', 'false')\", \"sm.is_deleted = FALSE\", StringComparison.Ordinal);",
        "app/SvcApp/SrtRepo.cs|AND linked_return_doc_id IS NULL AND is_deleted = 0;",
        "app/SvcApp/SrtRepo.cs|WHERE rma_id = $id AND company_id = $company AND status = 'Requested' AND is_deleted = 0;",
        "app/SvcApp/StkPost.cs|WHERE company_id=$c AND is_deleted=0",
        "app/SvcApp/TaxSvc.cs|var activeItemPredicate = DatabaseRuntime.IsPostgreSql() ? \"is_deleted = FALSE\" : \"COALESCE(is_deleted,0)=0\";",
        "app/Views/PosSalesWin.cs|AND COALESCE(d.is_deleted, 0) = 0",
        "app/Views/PosSalesWin.cs|AND t.doc_kind = d.doc_kind AND COALESCE(t.is_deleted, FALSE) = FALSE",
        "src/Infra/ComDocRepo.cs|WHERE doc_id = @doc AND is_deleted = 0",
        "src/Infra/ComRp.cs|private string NotDeleted => IsPg ? \"is_deleted = false\" : \"is_deleted = 0\";",
        "src/Infra/CrmRp.cs|\"SELECT doc_kind FROM sales_documents WHERE doc_id = @id AND (company_id = @c OR LOWER(company_id) = LOWER(@guid)) AND is_deleted = 0\"))",
        "src/Infra/CrmRp.cs|AND {(IsPg ? \"o.is_deleted = false\" : \"o.is_deleted = 0\")})",
        "src/Infra/CtrRp.cs|AND o.is_deleted = 0 AND o.contract_id = @contract",
        "src/Infra/CtrRp.cs|private string NotDeleted => IsPg ? \"is_deleted = false\" : \"is_deleted = 0\";",
        "src/Infra/DocSrch.cs|var deletedExpr = Pg ? \"COALESCE(a.is_deleted, false) = false\" : \"COALESCE(a.is_deleted, 0) = 0\";",
        "src/Infra/JrnRp.cs|+ \"is_deleted = 0\"",
        "src/Infra/MfgOdR.cs|$\"SELECT COUNT(*) FROM warehouses WHERE company_id = @company AND (CAST(warehouse_code AS TEXT) = @code OR CAST(warehouse_id AS TEXT) = @code) AND is_deleted = 0\");",
        "src/Infra/MfgOdR.cs|$\"SELECT warehouse_id FROM warehouses WHERE company_id = @company AND CAST(warehouse_code AS TEXT) = @code AND is_deleted = 0 ORDER BY warehouse_id LIMIT 1\");",
        "src/Infra/MfgOdR.cs|$\"SELECT warehouse_id FROM warehouses WHERE company_id = @company AND warehouse_id = @id AND is_deleted = 0 LIMIT 1\");",
        "src/Infra/PosRp.cs|AND COALESCE(t.is_active, TRUE) = TRUE",
        "src/Infra/PosRp.cs|AND COALESCE(t.is_deleted, FALSE) = FALSE",
        "src/Infra/PosRp.cs|AND COALESCE(w.is_active, 1) = 1",
        "src/Infra/PosRp.cs|AND COALESCE(w.is_deleted, 0) = 0",
        "src/Infra/PosRp.cs|private string NotDeleted => _provider == \"PostgreSQL\" ? \"is_deleted = false\" : \"is_deleted = 0\";",
        "src/Infra/PurReqWfRepo.cs|await using(var check=Cmd(c,t,\"SELECT COUNT(*) FROM purchase_documents WHERE company_id=@c AND doc_id=@id AND doc_kind='PRQ' AND is_deleted=0\")){Add(check,\"@c\",Co(company));Add(check,\"@id\",id);if(Convert.ToInt64(await check.ExecuteScalarAsync(ct).ConfigureAwait(false),CultureInfo.InvariantCulture)==0)throw new InvalidOperationException(\"Purchase requisition document was not found.\");}",
        "src/Infra/PurReqWfRepo.cs|await using(var check=Cmd(c,t,\"SELECT created_by,doc_date,grand_total,exchange_rate FROM purchase_documents WHERE company_id=@c AND doc_id=@id AND doc_kind='PRQ' AND status='Draft' AND is_deleted=0\")){Add(check,\"@c\",Co(company));Add(check,\"@id\",id);await using var r=await check.ExecuteReaderAsync(ct).ConfigureAwait(false);if(!await r.ReadAsync(ct).ConfigureAwait(false))throw new InvalidOperationException(\"Only a draft purchase requisition can be submitted.\");docDate=DateOnly.Parse(Convert.ToString(r.GetValue(1),CultureInfo.InvariantCulture)!,CultureInfo.InvariantCulture);var total=Convert.ToDecimal(r.GetValue(2),CultureInfo.InvariantCulture);var rate=Convert.ToDecimal(r.GetValue(3),CultureInfo.InvariantCulture);estimatedBase=total*(rate>0?rate:1m);}",
        "src/Infra/SalesPricing.cs|AND COALESCE(g.is_deleted, 0) = 0",
        "src/Infra/SalesPricing.cs|var notDeletedGroupRule = isPg ? \"r.is_deleted = FALSE\" : \"r.is_deleted = 0\";",
        "src/Infra/Withholding.cs|/// (company_tax_rules.is_withholding = 1 AND is_default = 1).",
    };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")) &&
                Directory.Exists(Path.Combine(dir.FullName, "dba", "mig", "postgresql")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Repository root not found above the test output.");
    }

    private static string Base(string type) =>
        type.Contains("BOOL") ? "BOOL" :
        type.Contains("INT") ? "INT" : type;

    /// <summary>table -> column -> BOOL/INT/other, from the shipped
    /// PostgreSQL migration bundles. CREATE TABLE / ADD COLUMN with
    /// IF NOT EXISTS keep the first definition (the one a fresh
    /// database actually gets); plain redefinitions and ALTER COLUMN
    /// TYPE overwrite.</summary>
    private static Dictionary<string, Dictionary<string, string>> ParseSchema(string root)
    {
        var tables = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var created = new HashSet<string>(StringComparer.Ordinal);
        var dir = Path.Combine(root, "dba", "mig", "postgresql");
        foreach (var file in Directory.GetFiles(dir, "*.sql").OrderBy(f => f, StringComparer.Ordinal))
        {
            var sql = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(sql,
                @"CREATE TABLE( IF NOT EXISTS)?\s+(?:public\.)?(\w+)\s*\((.*?)\n\s*\);",
                RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                var name = m.Groups[2].Value.ToLowerInvariant();
                if (m.Groups[1].Success && created.Contains(name))
                    continue;
                created.Add(name);
                var cols = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var raw in m.Groups[3].Value.Split('\n'))
                {
                    var cm = Regex.Match(raw.Trim().TrimEnd(','),
                        @"^""?(\w+)""?\s+([A-Za-z]+(?:\s+[A-Za-z]+)?)");
                    if (!cm.Success) continue;
                    var col = cm.Groups[1].Value.ToLowerInvariant();
                    if (col is "primary" or "unique" or "foreign" or "check" or "constraint")
                        continue;
                    cols[col] = Base(cm.Groups[2].Value.ToUpperInvariant());
                }
                if (!tables.TryGetValue(name, out var existing))
                    tables[name] = existing = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (colName, colType) in cols)
                    existing[colName] = colType;
            }
            foreach (Match m in Regex.Matches(sql,
                @"ALTER TABLE\s+(?:public\.)?(\w+)\s+ADD COLUMN( IF NOT EXISTS)?\s+""?(\w+)""?\s+([A-Za-z]+(?:\s+[A-Za-z]+)?)",
                RegexOptions.IgnoreCase))
            {
                var name = m.Groups[1].Value.ToLowerInvariant();
                var col = m.Groups[3].Value.ToLowerInvariant();
                if (!tables.TryGetValue(name, out var cols))
                    tables[name] = cols = new Dictionary<string, string>(StringComparer.Ordinal);
                if (m.Groups[2].Success && cols.ContainsKey(col))
                    continue;
                cols[col] = Base(m.Groups[4].Value.ToUpperInvariant());
            }
            foreach (Match m in Regex.Matches(sql,
                @"ALTER TABLE\s+(?:public\.)?(\w+)\s+ALTER COLUMN\s+""?(\w+)""?\s+(?:SET DATA )?TYPE\s+([A-Za-z]+)",
                RegexOptions.IgnoreCase))
            {
                var name = m.Groups[1].Value.ToLowerInvariant();
                if (tables.TryGetValue(name, out var cols))
                    cols[m.Groups[2].Value.ToLowerInvariant()] =
                        Base(m.Groups[3].Value.ToUpperInvariant());
            }
        }
        return tables;
    }

    private static string Normalize(string line) =>
        Regex.Replace(line.Trim(), @"\s+", " ");

    [Fact]
    public void FlagPredicates_MatchPostgreSqlSchemaTypes()
    {
        var root = RepoRoot();
        var schema = ParseSchema(root);
        Assert.True(schema.Count > 200, $"schema parse found only {schema.Count} tables");
        // Pin the known legacy INTEGER flags so a schema change
        // forces a conscious review of this guard.
        Assert.Equal("INT", schema["sales_documents"]["is_deleted"]);
        Assert.Equal("INT", schema["purchase_documents"]["is_deleted"]);
        Assert.Equal("INT", schema["warehouses"]["is_active"]);
        Assert.Equal("BOOL", schema["pos_terminals"]["is_deleted"]);
        Assert.Equal("BOOL", schema["company_tax_rules"]["is_withholding"]);

        var flagCols = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cols in schema.Values)
            foreach (var (col, type) in cols)
                if (type == "BOOL" ||
                    (type == "INT" && Regex.IsMatch(col, @"^(is|has|allow)_")))
                    flagCols.Add(col);
        var colAlt = string.Join("|", flagCols.OrderBy(c => c, StringComparer.Ordinal));
        var predicate = new Regex(
            $@"(?:\b\w+\.)?\b({colAlt})\b\s*(=|<>|!=)\s*(FALSE|TRUE|0|1)\b",
            RegexOptions.IgnoreCase);
        var coalesce = new Regex(
            $@"COALESCE\(\s*(?:\w+\.)?({colAlt})\s*,\s*(FALSE|TRUE|0|1)\s*\)",
            RegexOptions.IgnoreCase);
        var word = new Regex(@"\b[a-z][a-z0-9_]*\b", RegexOptions.IgnoreCase);

        var offenders = new List<string>();
        foreach (var area in new[] { "app", "src" })
        {
            var areaDir = Path.Combine(root, area);
            foreach (var file in Directory.GetFiles(areaDir, "*.cs", SearchOption.AllDirectories)
                         .OrderBy(f => f, StringComparer.Ordinal))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                var lines = File.ReadAllLines(file);
                // Table names mentioned per line, for statement context.
                var mentions = lines.Select(line =>
                    word.Matches(line)
                        .Select(m => m.Value.ToLowerInvariant())
                        .Where(schema.ContainsKey)
                        .ToHashSet(StringComparer.Ordinal)).ToArray();
                for (var i = 0; i < lines.Length; i++)
                {
                    var hits = predicate.Matches(lines[i])
                        .Select(m => (Col: m.Groups[1].Value.ToLowerInvariant(),
                                      Lit: m.Groups[3].Value.ToUpperInvariant()))
                        .Concat(coalesce.Matches(lines[i])
                            .Select(m => (Col: m.Groups[1].Value.ToLowerInvariant(),
                                          Lit: m.Groups[2].Value.ToUpperInvariant())));
                    foreach (var (col, lit) in hits)
                    {
                        var litKind = lit is "FALSE" or "TRUE" ? "BOOL" : "INT";
                        var windowTables = new HashSet<string>(StringComparer.Ordinal);
                        for (var j = Math.Max(0, i - 25); j <= Math.Min(lines.Length - 1, i + 10); j++)
                            windowTables.UnionWith(mentions[j]);
                        var mismatch = windowTables
                            .Where(t => schema[t].TryGetValue(col, out var type) &&
                                        type is "BOOL" or "INT" && type != litKind)
                            .OrderBy(t => t, StringComparer.Ordinal)
                            .ToList();
                        if (mismatch.Count == 0)
                            continue;
                        if (Suppressed(lines, i, col, lit))
                            continue;
                        var key = $"{rel}|{Normalize(lines[i])}";
                        if (!Allowlist.Contains(key))
                            offenders.Add(
                                $"{rel}:{i + 1} {col} vs {lit} (mismatch: {string.Join(",", mismatch)}) :: {Normalize(lines[i])}");
                    }
                }
            }
        }
        Assert.True(offenders.Count == 0,
            "Flag predicates disagreeing with PostgreSQL schema types " +
            "(fix the literal for the table, or review onto the allowlist):\n" +
            string.Join("\n", offenders));
    }

    /// <summary>Provider-paired arms and SQLite-only blocks are
    /// correct by construction: an INT literal whose neighbouring
    /// lines carry the FALSE/TRUE arm under a provider marker is
    /// the SQLite arm; a hit whose nearest preceding provider
    /// token is Sqlite runs only on SQLite.</summary>
    private static bool Suppressed(string[] lines, int i, string col, string lit)
    {
        var near = string.Join("\n",
            lines.Skip(Math.Max(0, i - 8)).Take(17));
        if (lit is "0" or "1")
        {
            var opposite = Regex.IsMatch(near,
                $@"\b{col}\b\s*(=|<>|!=)\s*(FALSE|TRUE)",
                RegexOptions.IgnoreCase) || Regex.IsMatch(near,
                $@"COALESCE\(\s*(?:\w+\.)?{col}\s*,\s*(FALSE|TRUE)\)",
                RegexOptions.IgnoreCase);
            var marker = Regex.IsMatch(near,
                @"IsPostgreSql|IsPg|isPg|provider|Provider");
            if (opposite && marker)
                return true;
            if (Regex.IsMatch(lines[i],
                    $@"\b{col}\b\s*(=|<>|!=)\s*(FALSE|TRUE)",
                    RegexOptions.IgnoreCase) ||
                Regex.IsMatch(lines[i],
                    $@"COALESCE\(\s*(?:\w+\.)?{col}\s*,\s*(FALSE|TRUE)\)",
                    RegexOptions.IgnoreCase))
                return true;
        }
        for (var j = i - 1; j >= Math.Max(0, i - 200); j--)
        {
            if (lines[j].Contains("Npgsql"))
                return false;
            if (Regex.IsMatch(lines[j], "Sqlite|SQLite"))
                return true;
        }
        return false;
    }

    [Fact]
    public void SaveDraft_PostgreSqlInsert_HasSupplierCreditNoteRefColumn()
    {
        // B1: the PostgreSQL INSERT once omitted the column while
        // binding $cnref, so every new draft failed on PostgreSQL.
        var invRepo = File.ReadAllText(Path.Combine(
            RepoRoot(), "app", "SvcApp", "InvRepo.cs"));
        var occurrences = Regex.Matches(invRepo,
            @"reference_no, supplier_credit_note_ref, branch_name").Count;
        Assert.True(occurrences >= 2,
            $"expected supplier_credit_note_ref in both SaveDraft inserts, found {occurrences}");
    }

    [Fact]
    public void TaxLoad_FailsLoudInsteadOfSilentZeroTax()
    {
        var taxSvc = File.ReadAllText(Path.Combine(
            RepoRoot(), "app", "SvcApp", "TaxSvc.cs"));
        Assert.Contains("COALESCE(r.is_withholding, FALSE) = FALSE", taxSvc);
        var loadCodes = taxSvc.Substring(
            taxSvc.IndexOf("LoadCodes", StringComparison.Ordinal));
        Assert.Contains("ErrorCodes.DatabaseQueryFailed", loadCodes);
    }

    [Fact]
    public void ConversionValueConverter_IsStrictAndExplicit()
    {
        // Issue 38 copy stage: SQLite storage classes convert to the
        // PostgreSQL column type explicitly; anything invalid or
        // lossy is rejected naming table.column, never coerced.
        Assert.Equal(true, DbConv.ConvertValueForPostgres(
            1L, "boolean", "bool", "items", "is_deleted"));
        Assert.Equal(false, DbConv.ConvertValueForPostgres(
            "0", "boolean", "bool", "items", "is_deleted"));
        Assert.Equal(1234.56m, DbConv.ConvertValueForPostgres(
            1234.56d, "numeric", "numeric", "journal_entry_lines", "debit"));
        Assert.Equal(42L, DbConv.ConvertValueForPostgres(
            "42", "bigint", "int8", "items", "item_id"));
        var guid = Guid.NewGuid();
        Assert.Equal(guid, DbConv.ConvertValueForPostgres(
            guid.ToString("D"), "uuid", "uuid", "companies", "company_id"));
        Assert.Equal(new DateOnly(2026, 12, 25),
            DbConv.ConvertValueForPostgres(
                "2026-12-25", "date", "date", "journal_entries", "entry_date"));
        Assert.Null(DbConv.ConvertValueForPostgres(
            "", "timestamp without time zone", "timestamp",
            "items", "deleted_at"));
        Assert.Equal("{\"a\":1}", DbConv.ConvertValueForPostgres(
            "{\"a\":1}", "jsonb", "jsonb", "items", "units_json"));

        var boolean = Assert.Throws<InvalidDataException>(() =>
            DbConv.ConvertValueForPostgres(
                2L, "boolean", "bool", "items", "is_deleted"));
        Assert.Contains("items.is_deleted", boolean.Message);
        Assert.Throws<InvalidDataException>(() =>
            DbConv.ConvertValueForPostgres(
                1.5d, "bigint", "int8", "items", "item_id"));
        Assert.Throws<InvalidDataException>(() =>
            DbConv.ConvertValueForPostgres(
                "not-a-date", "date", "date", "journal_entries", "entry_date"));
        Assert.Throws<InvalidDataException>(() =>
            DbConv.ConvertValueForPostgres(
                "{broken", "jsonb", "jsonb", "items", "units_json"));
        Assert.Throws<InvalidDataException>(() =>
            DbConv.ConvertValueForPostgres(
                "text", "bytea", "bytea", "items", "image_data"));
    }

    [Fact]
    public void ConversionPreflight_ComparesStructuralParity()
    {
        // Issue 38: the read-only preflight must compare index,
        // trigger, check-constraint and default parity, not only
        // tables/columns. Guard the catalog queries on both engines
        // and forbid the old "not compared" disclaimer returning.
        var dbChk = File.ReadAllText(Path.Combine(
            RepoRoot(), "src", "Infra", "DbChk.cs"));
        Assert.Contains("StructuralParityWarningsAsync", dbChk);
        Assert.Contains("pragma_index_list", dbChk);
        Assert.Contains("pg_index", dbChk);
        Assert.Contains("pg_trigger", dbChk);
        Assert.Contains("pg_constraint", dbChk);
        Assert.Contains("column_default IS NOT NULL", dbChk);
        Assert.DoesNotContain("parity are not compared", dbChk);
    }
}
