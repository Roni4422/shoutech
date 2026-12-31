using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.Infrastructure;

/// <summary>
/// Contract-price hook (W7a step a). Since W7c the contracts module
/// supplies <see cref="ContractPriceSource"/> (ContractRepository.cs),
/// which reads the agreed contract lines;
/// <see cref="NullContractPriceSource"/> remains for callers that
/// explicitly opt out. The resolver's order does not change.
/// </summary>
public interface IContractPriceSource
{
    decimal? TryGetPrice(
        DbConnection connection, DbTransaction transaction, string provider,
        IReadOnlyList<string> companyKeys, string? partyCode,
        long itemId, string itemCode, string? unit, string? currency, string asOfDate);
}

/// <summary>The pre-W7c contract source: no contracts exist, so no hit.</summary>
public sealed class NullContractPriceSource : IContractPriceSource
{
    public static readonly NullContractPriceSource Instance = new();

    public decimal? TryGetPrice(
        DbConnection connection, DbTransaction transaction, string provider,
        IReadOnlyList<string> companyKeys, string? partyCode,
        long itemId, string itemCode, string? unit, string? currency, string asOfDate)
        => null;
}

/// <summary>
/// THE sales price-resolution path (sales cycle W7a, spec §12). Before
/// this class every window took the item-card price or manual entry;
/// the stored pricing data (customer_prices, item_price_list, party
/// price_tier, discount_rules, bonus fields) was written but never read.
///
/// Resolution order — first hit wins, every level company-scoped and,
/// where the data supports it, filtered by validity dates, UOM and
/// currency:
///   (a) contract prices via <see cref="IContractPriceSource"/> (hook;
///       returns nothing until the W7c contracts module exists);
///   (b) customer_prices for the exact (party, item);
///   (c) item_price_list at the party's price_tier level, validity /
///       unit / currency filtered;
///   (d) the item card's tier column for the party's price_tier
///       (Sale→price_list, Wholesale→price_wholesale,
///       Special→price_special);
///   (e) the item card sale price (price_list).
/// Price types only (Man 2026-12-24): sale, purchase, cost,
/// half-wholesale, wholesale, special, average, plus history-derived
/// last sale to customer and last purchase from supplier.
/// Distributor/supplier and retail/work/export/online/minimum/
/// approved deleted.
/// Independently of the price level, the automatic discount is the
/// HIGHEST qualifying discount_rules percentage among the CUSTOMER rule
/// for the party and the ITEM rule for the item whose min_qty
/// the line quantity reaches (rules never stack), and BXGY free
/// quantity is floor(qty / bonus_buy_qty) * bonus_qty (migration 099
/// added bonus_buy_qty; bonus_qty/bonus_item_code are from 013).
/// </summary>
public sealed class SalesPriceResolver
{
    private readonly IContractPriceSource _contracts;

    public SalesPriceResolver(IContractPriceSource? contracts = null)
        => _contracts = contracts ?? NullContractPriceSource.Instance;

    /// <summary>The shared resolver, wired (W7c) with the real
    /// contract price source: resolution level (a) now reads
    /// sct_contract_lines of the party's active contracts.</summary>
    public static readonly SalesPriceResolver Default = new(ContractPriceSource.Instance);

    public PriceResolution Resolve(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string? partyCode, long itemId, string? itemCode,
        decimal qty, string? unit = null, string? currency = null, string? asOfDate = null,
        string channel = "ALL",
        IReadOnlyList<(long ItemId, decimal Qty)>? documentLines = null)
    {
        if (itemId <= 0 && string.IsNullOrWhiteSpace(itemCode))
            return new PriceResolution(0m, PriceSources.None, 0m, 0m, null, null);
        var isPg = IsPg(provider);
        var notDeleted = isPg ? "is_deleted = FALSE" : "is_deleted = 0";
        var keys = CompanyKeys(connection, transaction, provider, companyKey);
        var inList = string.Join(", ", keys.Select((_, i) => $"@co{i}"));
        var date = string.IsNullOrWhiteSpace(asOfDate)
            ? AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : asOfDate.Trim();

        DbCommand Create(string sql)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command;
        }

        void Add(DbCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        void AddKeys(DbCommand command)
        {
            for (var i = 0; i < keys.Count; i++)
                Add(command, $"@co{i}", keys[i]);
        }

        decimal? Scalar(string sql, Action<DbCommand> bind)
        {
            using var command = Create(sql);
            bind(command);
            var value = command.ExecuteScalar();
            return value is null or DBNull ? null : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        }

        // ---- Item card (levels d/e + limits + bonus + cost) -------
        long matId = itemId;
        string matCode = itemCode?.Trim() ?? string.Empty;
        decimal priceList = 0m, bonusQty = 0m, bonusBuyQty = 0m;
        string? bonusItemCode = null;
        string? unitsJson = null;
        var tierColumns = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var hasBonusBuy = PartyLedger.ColumnExists(connection, transaction, provider, "items", "bonus_buy_qty");
        using (var card = Create($"""
            SELECT item_id, code, price_wholesale, price_special, price_list,
                   bonus_qty,
                   {(hasBonusBuy ? "bonus_buy_qty" : "0")}, bonus_item_code, units_json
            FROM items
            WHERE company_id IN ({inList}) AND {(matId > 0 ? "item_id = @mat" : "code = @matCode")} AND {notDeleted}
            LIMIT 1
            """))
        {
            AddKeys(card);
            if (matId > 0) Add(card, "@mat", matId); else Add(card, "@matCode", matCode);
            using var reader = card.ExecuteReader();
            if (reader.Read())
            {
                matId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                matCode = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? matCode;
                decimal Col(int i) => reader.IsDBNull(i) ? 0m : Convert.ToDecimal(reader.GetValue(i), CultureInfo.InvariantCulture);
                tierColumns["Wholesale"] = Col(2);
                tierColumns["Special"] = Col(3);
                priceList = Col(4);
                tierColumns["Sale"] = priceList;
                tierColumns["List"] = priceList;
                bonusQty = Col(5);
                bonusBuyQty = Col(6);
                bonusItemCode = reader.IsDBNull(7) ? null : Convert.ToString(reader.GetValue(7), CultureInfo.InvariantCulture);
                unitsJson = reader.IsDBNull(8) ? null : Convert.ToString(reader.GetValue(8), CultureInfo.InvariantCulture);
            }
        }

        var unitCardPrices = new Dictionary<string, Dictionary<string, decimal>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, decimal>? firstUnitCardPrices = null;
        if (!string.IsNullOrWhiteSpace(unitsJson))
        {
            try
            {
                using var unitsDocument = JsonDocument.Parse(unitsJson);
                if (unitsDocument.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var row in unitsDocument.RootElement.EnumerateArray())
                    {
                        if (row.ValueKind != JsonValueKind.Object)
                            continue;

                        string unitName = string.Empty;
                        foreach (var field in row.EnumerateObject())
                        {
                            if (field.Name.Equals("UnitName", StringComparison.OrdinalIgnoreCase))
                            {
                                unitName = field.Value.ValueKind == JsonValueKind.String
                                    ? field.Value.GetString() ?? string.Empty
                                    : string.Empty;
                                break;
                            }
                        }
                        if (string.IsNullOrWhiteSpace(unitName))
                            continue;

                        var prices = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                        foreach (var field in row.EnumerateObject())
                        {
                            if (field.Name is not ("PriceSale" or "PricePurchase"
                                or "PriceHalfWholesale" or "PriceWholesale"
                                or "PriceSpecial"))
                                continue;

                            decimal amount;
                            if (field.Value.ValueKind == JsonValueKind.Number
                                && field.Value.TryGetDecimal(out amount))
                                prices[field.Name] = amount;
                            else if (field.Value.ValueKind == JsonValueKind.String
                                && decimal.TryParse(field.Value.GetString(), NumberStyles.Any,
                                    CultureInfo.InvariantCulture, out amount))
                                prices[field.Name] = amount;
                        }

                        if (prices.Count == 0)
                            continue;
                        unitCardPrices[unitName.Trim()] = prices;
                        firstUnitCardPrices ??= prices;
                    }
                }
            }
            catch (JsonException)
            {
                // A malformed optional unit-price payload must not block
                // the established item-card and price-list fallbacks.
            }
        }

        decimal? UnitCardPrice(string? propertyName)
        {
            if (string.IsNullOrWhiteSpace(propertyName))
                return null;
            var prices = !string.IsNullOrWhiteSpace(unit)
                && unitCardPrices.TryGetValue(unit.Trim(), out var selectedPrices)
                    ? selectedPrices
                    : string.IsNullOrWhiteSpace(unit) ? firstUnitCardPrices : null;
            return prices is not null && prices.TryGetValue(propertyName, out var amount)
                ? amount
                : null;
        }

        // ---- Party price tier ------------------------------------------
        string? tier = null;
        if (!string.IsNullOrWhiteSpace(partyCode)
            && PartyLedger.TableExists(connection, transaction, provider, "parties"))
        {
            tier = ScalarText(Create, AddKeys,
                $"SELECT price_tier FROM parties WHERE company_id IN ({inList}) AND code = @party AND {notDeleted} LIMIT 1",
                command => Add(command, "@party", partyCode.Trim()));
        }

        decimal? price = null;
        var source = PriceSources.None;

        // (a) Contract hook — no contracts module yet (W7c).
        if (price is null)
        {
            price = _contracts.TryGetPrice(connection, transaction, provider, keys,
                partyCode, matId, matCode, unit, currency, date);
            if (price is not null) source = PriceSources.Contract;
        }

        // (b) customer_prices for the exact party + item.
        if (price is null && !string.IsNullOrWhiteSpace(partyCode) && matCode.Length > 0
            && PartyLedger.TableExists(connection, transaction, provider, "customer_prices"))
        {
            var active = isPg ? "is_active = TRUE" : "is_active = 1";
            price = Scalar(
                $"SELECT price FROM customer_prices WHERE company_id IN ({inList}) AND party_code = @party AND item_code = @matCode AND {active} AND {notDeleted} AND price > 0 LIMIT 1",
                command =>
                {
                    AddKeys(command);
                    Add(command, "@party", partyCode.Trim());
                    Add(command, "@matCode", matCode);
                });
            if (price is not null) source = PriceSources.CustomerPrice;
        }

        // (c) item_price_list at the party's tier level.
        if (price is null && !string.IsNullOrWhiteSpace(tier) && matId > 0
            && PartyLedger.TableExists(connection, transaction, provider, "item_price_list"))
        {
            price = Scalar(
                $"""
                SELECT price FROM item_price_list
                WHERE company_id IN ({inList}) AND item_id = @mat AND price_level = @tier
                  AND (valid_from IS NULL OR valid_from = '' OR valid_from <= @date)
                  AND (valid_to IS NULL OR valid_to = '' OR valid_to >= @date)
                  AND (unit_name IS NULL OR unit_name = '' OR unit_name = @unit)
                  AND (currency IS NULL OR currency = '' OR @currency = '' OR currency = @currency)
                AND price > 0
                ORDER BY valid_from DESC
                LIMIT 1
                """,
                command =>
                {
                    AddKeys(command);
                    Add(command, "@mat", matId);
                    Add(command, "@tier", tier!.Trim());
                    Add(command, "@date", date);
                    Add(command, "@unit", (object?)unit?.Trim() ?? DBNull.Value);
                    Add(command, "@currency", currency?.Trim() ?? string.Empty);
                });
            if (price is not null) source = PriceSources.PriceListTier;
        }

        // (d) The card's tier column for the party's tier. Unit rows
        // carry their own card-tier prices in units_json; prefer that
        // value for a non-default unit before falling back to the
        // legacy item-level columns.
        var unitTierProperty = tier?.Trim().ToUpperInvariant() switch
        {
            "SALE" or "LIST" => "PriceSale",
            "HALFWHOLESALE" => "PriceHalfWholesale",
            "WHOLESALE" => "PriceWholesale",
            "SPECIAL" => "PriceSpecial",
            _ => null
        };
        var unitTierPrice = UnitCardPrice(unitTierProperty);
        if (price is null && unitTierPrice is > 0m)
        {
            price = unitTierPrice;
            source = PriceSources.TierColumn;
        }
        if (price is null && !string.IsNullOrWhiteSpace(tier)
            && tierColumns.TryGetValue(tier.Trim(), out var tierPrice) && tierPrice > 0m)
        {
            price = tierPrice;
            source = PriceSources.TierColumn;
        }

        // (e) Item card fallback. A selected unit uses its own
        // list/retail values when present; the item-level columns
        // remain the compatibility fallback for legacy cards.
        if (price is null)
        {
            var unitListPrice = UnitCardPrice("PriceSale") ?? 0m;
            price = unitListPrice > 0m ? unitListPrice
                : priceList;
            source = PriceSources.ItemCard;
        }

        // ---- Automatic discount: highest qualifying rule, no stacking --
        var discount = 0m;
        if (PartyLedger.TableExists(connection, transaction, provider, "discount_rules"))
        {
            var active = isPg ? "is_active = TRUE" : "is_active = 1";
            using var rules = Create($"""
                SELECT scope, target_code, discount_pct, min_qty FROM discount_rules
                WHERE company_id IN ({inList}) AND {active} AND {notDeleted}
                  AND ((scope = 'CUSTOMER' AND target_code = @party)
                    OR (scope = 'ITEM' AND target_code = @matCode))
                """);
            AddKeys(rules);
            Add(rules, "@party", partyCode?.Trim() ?? string.Empty);
            Add(rules, "@matCode", matCode);
            using var reader = rules.ExecuteReader();
            while (reader.Read())
            {
                var pct = Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture);
                var minQty = reader.IsDBNull(3) ? 0m : Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture);
                if (qty >= minQty && pct > discount)
                    discount = pct;
            }
        }

        // ---- Item-card BXGY ----------------------------------------
        var freeQty = bonusBuyQty > 0m && bonusQty > 0m && qty >= bonusBuyQty
            ? Math.Floor(qty / bonusBuyQty) * bonusQty
            : 0m;

        // ---- Group promotions ------------------------------------------
        // One active group rule wins by explicit priority, then newest
        // validity start. The same item can belong to multiple groups;
        // only one group rule is selected. A group discount competes with
        // customer/item discounts using the best percentage; a gift
        // may accompany an independently eligible price discount.
        string? promotionId = null;
        string? promotionTitle = null;
        var promotionExclusive = false;
        if (matId > 0
            && PartyLedger.TableExists(connection, transaction, provider, "group_promotion_rules")
            && PartyLedger.TableExists(connection, transaction, provider, "item_group_items"))
        {
            var activeGroupRule = isPg ? "r.is_active = TRUE" : "r.is_active = 1";
            var notDeletedGroupRule = isPg ? "r.is_deleted = FALSE" : "r.is_deleted = 0";
            using var groupRule = Create($"""
                SELECT r.id, r.title, r.offer_type, r.discount_pct,
                       r.gift_item_code, r.gift_qty, r.min_qty,
                       r.group_id, r.channel, r.qty_mode, r.concurrency
                FROM group_promotion_rules r
                INNER JOIN item_groups g
                    ON g.company_id = r.company_id
                   AND g.group_id = r.group_id
                   AND g.kind = 'itemsGroup'
                   AND COALESCE(g.is_deleted, 0) = 0
                   AND g.status = 'Active'
                INNER JOIN item_group_items gi
                    ON gi.company_id = r.company_id
                   AND gi.group_id = r.group_id
                   AND gi.item_id = @itemId
                WHERE r.company_id IN ({inList})
                  AND {activeGroupRule}
                  AND {notDeletedGroupRule}
                  AND (r.customer_code IS NULL OR TRIM(r.customer_code) = '' OR r.customer_code = @party)
                  AND (r.valid_from IS NULL OR r.valid_from <= @date)
                  AND (r.valid_to IS NULL OR r.valid_to >= @date)
                  AND (r.channel = 'ALL' OR r.channel = @channel)
                ORDER BY r.priority ASC, r.min_qty DESC, COALESCE(r.valid_from, '') DESC, r.id
                """);
            AddKeys(groupRule);
            Add(groupRule, "@itemId", matId);
            Add(groupRule, "@party", partyCode?.Trim() ?? string.Empty);
            Add(groupRule, "@date", date);
            Add(groupRule, "@channel", string.IsNullOrWhiteSpace(channel) ? "ALL" : channel.Trim().ToUpperInvariant());
            var candidates = new List<(string? Id, string? Title, string? Type, decimal Discount,
                string? GiftCode, decimal GiftQty, decimal MinQty, long GroupId,
                string QtyMode, string Concurrency)>();
            using (var groupReader = groupRule.ExecuteReader())
            {
                while (groupReader.Read())
                {
                    candidates.Add((
                        Convert.ToString(groupReader.GetValue(0), CultureInfo.InvariantCulture),
                        Convert.ToString(groupReader.GetValue(1), CultureInfo.InvariantCulture),
                        Convert.ToString(groupReader.GetValue(2), CultureInfo.InvariantCulture),
                        groupReader.IsDBNull(3) ? 0m : Convert.ToDecimal(groupReader.GetValue(3), CultureInfo.InvariantCulture),
                        groupReader.IsDBNull(4) ? null : Convert.ToString(groupReader.GetValue(4), CultureInfo.InvariantCulture),
                        groupReader.IsDBNull(5) ? 0m : Convert.ToDecimal(groupReader.GetValue(5), CultureInfo.InvariantCulture),
                        groupReader.IsDBNull(6) ? 0m : Convert.ToDecimal(groupReader.GetValue(6), CultureInfo.InvariantCulture),
                        Convert.ToInt64(groupReader.GetValue(7), CultureInfo.InvariantCulture),
                        Convert.ToString(groupReader.GetValue(9), CultureInfo.InvariantCulture) ?? "LINE",
                        Convert.ToString(groupReader.GetValue(10), CultureInfo.InvariantCulture) ?? "BEST"));
                }
            }
            // Central group policy (membership / conditions / caller are
            // separate): channel already filtered; qty_mode GROUP adds the
            // quantities of every document line whose item belongs to
            // the rule's group (mixed quantities), LINE uses this line only.
            // First qualifying rule in priority order wins; EXCLUSIVE takes
            // the group discount even when an independent discount is higher.
            foreach (var rule in candidates)
            {
                var effectiveQty = qty;
                var isFirstGroupLine = true;
                if (string.Equals(rule.QtyMode, "GROUP", StringComparison.OrdinalIgnoreCase)
                    && documentLines is { Count: > 0 })
                {
                    var memberIds = new HashSet<long>();
                    using var members = Create($"""
                        SELECT item_id FROM item_group_items
                        WHERE company_id IN ({inList}) AND group_id = @groupId
                        """);
                    AddKeys(members);
                    Add(members, "@groupId", rule.GroupId);
                    using var memberReader = members.ExecuteReader();
                    while (memberReader.Read())
                        memberIds.Add(Convert.ToInt64(memberReader.GetValue(0), CultureInfo.InvariantCulture));
                    effectiveQty = documentLines
                        .Where(line => memberIds.Contains(line.ItemId))
                        .Sum(line => line.Qty);
                    var first = documentLines.FirstOrDefault(line => memberIds.Contains(line.ItemId));
                    isFirstGroupLine = first.ItemId == matId;
                }
                if (effectiveQty < rule.MinQty)
                    continue;
                if (string.Equals(rule.Type, "GIFT", StringComparison.OrdinalIgnoreCase)
                    && rule.GiftQty > 0m && !string.IsNullOrWhiteSpace(rule.GiftCode))
                {
                    // A mixed-group gift is earned once per document, on the
                    // first group line; other lines must not duplicate it.
                    if (!isFirstGroupLine)
                        continue;
                    freeQty = GroupPromotionMath.GiftQuantity(effectiveQty, rule.MinQty, rule.GiftQty);
                    bonusItemCode = rule.GiftCode.Trim();
                    promotionId = rule.Id;
                    promotionTitle = rule.Title;
                    break;
                }
                if (string.Equals(rule.Type, "DISCOUNT", StringComparison.OrdinalIgnoreCase)
                    && (rule.Discount > discount
                        || string.Equals(rule.Concurrency, "EXCLUSIVE", StringComparison.OrdinalIgnoreCase)))
                {
                    discount = rule.Discount;
                    promotionId = rule.Id;
                    promotionTitle = rule.Title;
                    promotionExclusive = string.Equals(
                        rule.Concurrency, "EXCLUSIVE", StringComparison.OrdinalIgnoreCase);
                    break;
                }
            }
        }

        return new PriceResolution(
            price ?? 0m, source, discount, freeQty,
            string.IsNullOrWhiteSpace(bonusItemCode) ? null : bonusItemCode.Trim(),
            tier, promotionId, promotionTitle, promotionExclusive);
    }

    /// <summary>
    /// Resolves one explicitly selected invoice price level. A missing value
    /// remains missing; this method never silently substitutes another tier.
    /// Matching price-list rows take precedence over item-card tier fields,
    /// except cost/work/supplier/approved (migration 188), whose stored
    /// unit/card fields win and whose legacy mapping is only the fallback
    /// when those fields are empty.
    /// </summary>
    public decimal? ResolveExplicitPrice(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string? partyCode, long itemId, string? itemCode,
        string priceLevel, string? unit = null, string? currency = null,
        string? asOfDate = null)
    {
        if (string.IsNullOrWhiteSpace(priceLevel) ||
            (itemId <= 0 && string.IsNullOrWhiteSpace(itemCode)))
            return null;

        var isPg = IsPg(provider);
        var notDeleted = isPg ? "is_deleted = FALSE" : "is_deleted = 0";
        var keys = CompanyKeys(connection, transaction, provider, companyKey);
        if (keys.Count == 0) return null;
        var inList = string.Join(", ", keys.Select((_, i) => $"@co{i}"));
        var date = string.IsNullOrWhiteSpace(asOfDate)
            ? AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : asOfDate.Trim();

        DbCommand Create(string sql)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            for (var i = 0; i < keys.Count; i++)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = $"@co{i}";
                parameter.Value = keys[i];
                command.Parameters.Add(parameter);
            }
            return command;
        }

        void Add(DbCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        static decimal? ReadPrice(object? value)
            => value is null or DBNull ? null : Convert.ToDecimal(value, CultureInfo.InvariantCulture);

        long resolvedId = itemId;
        bool IsDefaultUnit()
        {
            if (string.IsNullOrWhiteSpace(unit)) return true;
            using var defaultCommand = Create($"SELECT COALESCE(NULLIF(default_unit, ''), unit1, '') FROM items WHERE company_id IN ({inList}) AND item_id = @mat AND {notDeleted} LIMIT 1");
            Add(defaultCommand, "@mat", resolvedId);
            var defaultUnit = Convert.ToString(defaultCommand.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
            return defaultUnit.Length > 0 &&
                   defaultUnit.Equals(unit.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        decimal? ReadUnitPrice(string propertyName)
        {
            using var unitsCommand = Create($"SELECT units_json FROM items WHERE company_id IN ({inList}) AND item_id = @mat AND {notDeleted} LIMIT 1");
            Add(unitsCommand, "@mat", resolvedId);
            var json = Convert.ToString(unitsCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                    return null;

                JsonElement? fallback = null;
                foreach (var row in document.RootElement.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object) continue;
                    fallback ??= row;
                    string unitName = string.Empty;
                    foreach (var field in row.EnumerateObject())
                    {
                        if (field.Name.Equals("UnitName", StringComparison.OrdinalIgnoreCase))
                        {
                            unitName = field.Value.GetString() ?? string.Empty;
                            break;
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(unit) &&
                        !unitName.Equals(unit.Trim(), StringComparison.OrdinalIgnoreCase))
                        continue;

                    foreach (var field in row.EnumerateObject())
                    {
                        if (!field.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (field.Value.ValueKind == JsonValueKind.Number &&
                            field.Value.TryGetDecimal(out var amount))
                            return amount;
                        if (field.Value.ValueKind == JsonValueKind.String &&
                            decimal.TryParse(field.Value.GetString(), NumberStyles.Any,
                                CultureInfo.InvariantCulture, out amount))
                            return amount;
                    }
                    if (string.IsNullOrWhiteSpace(unit))
                        break;
                }

                if (string.IsNullOrWhiteSpace(unit) && fallback is JsonElement first)
                {
                    foreach (var field in first.EnumerateObject())
                    {
                        if (field.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase) &&
                            field.Value.ValueKind == JsonValueKind.Number &&
                            field.Value.TryGetDecimal(out var amount))
                            return amount;
                    }
                }
            }
            catch (JsonException)
            {
                return null;
            }
            return null;
        }

        var code = itemCode?.Trim() ?? string.Empty;
        if (resolvedId <= 0)
        {
            using var find = Create($"SELECT item_id FROM items WHERE company_id IN ({inList}) AND code = @code AND {notDeleted} LIMIT 1");
            Add(find, "@code", code);
            var id = find.ExecuteScalar();
            if (id is null or DBNull) return null;
            resolvedId = Convert.ToInt64(id, CultureInfo.InvariantCulture);
        }

        var level = priceLevel.Trim();
        if (level.Equals("Customer", StringComparison.OrdinalIgnoreCase))
        {
            if (!IsDefaultUnit()) return null;
            if (string.IsNullOrWhiteSpace(partyCode) ||
                !PartyLedger.TableExists(connection, transaction, provider, "customer_prices"))
                return null;
            if (string.IsNullOrWhiteSpace(code))
            {
                using var codeCmd = Create($"SELECT code FROM items WHERE company_id IN ({inList}) AND item_id = @mat AND {notDeleted} LIMIT 1");
                Add(codeCmd, "@mat", resolvedId);
                code = Convert.ToString(codeCmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(code)) return null;
            var active = isPg ? "is_active = TRUE" : "is_active = 1";
            using var customer = Create($"""
                SELECT price FROM customer_prices
                WHERE company_id IN ({inList}) AND party_code = @party
                  AND item_code = @code AND {active} AND {notDeleted} AND price > 0
                LIMIT 1
                """);
            Add(customer, "@party", partyCode.Trim());
            Add(customer, "@code", code);
            return ReadPrice(customer.ExecuteScalar());
        }

        // Price types only (Man 2026-12-24): sale, purchase, cost,
        // half-wholesale, wholesale, special, average, plus the
        // history-derived last sale to customer / last purchase
        // from supplier. Distributor/supplier and retail/work/
        // export/online/minimum/approved are deleted: asking for
        // one resolves nothing. "LastPurchase" is kept as an alias
        // of last purchase from supplier.
        if (level.ToUpperInvariant() is not ("SALE" or "HALFWHOLESALE"
                or "WHOLESALE" or "SPECIAL"
                or "PURCHASE" or "COST" or "AVERAGESALE" or "AVERAGE"
                or "LASTCUSTOMERSALE" or "LASTSUPPLIERPURCHASE"
                or "LASTPURCHASE"))
            return null;

        // Average SALE price (Man 2026-12-24; there is no average
        // purchase price, only last purchase): quantity-weighted
        // average of posted sale
        // lines for this item (history-derived, never typed).
        if (level.Equals("AverageSale", StringComparison.OrdinalIgnoreCase)
            || level.Equals("Average", StringComparison.OrdinalIgnoreCase))
        {
            if (!PartyLedger.TableExists(connection, transaction, provider, "sales_document_lines"))
                return null;
            using var avg = Create($"""
                SELECT SUM(l.unit_price * l.qty), SUM(l.qty)
                FROM sales_document_lines l
                JOIN sales_documents d ON d.doc_id = l.doc_id
                WHERE d.company_id IN ({inList}) AND d.status = 'Posted'
                  AND d.doc_kind IN ('SAL', 'POS') AND l.item_id = @mat
                  AND l.unit_price > 0 AND l.qty > 0
                """);
            Add(avg, "@mat", resolvedId);
            using var avgReader = avg.ExecuteReader();
            if (!avgReader.Read() || avgReader.IsDBNull(1))
                return null;
            var avgQty = Convert.ToDecimal(avgReader.GetValue(1), CultureInfo.InvariantCulture);
            return avgQty > 0m
                ? Convert.ToDecimal(avgReader.GetValue(0), CultureInfo.InvariantCulture) / avgQty
                : null;
        }

        // Last sale to customer: latest posted sale line for this
        // item, scoped to the customer when one is supplied.
        if (level.Equals("LastCustomerSale", StringComparison.OrdinalIgnoreCase))
        {
            if (!PartyLedger.TableExists(connection, transaction, provider, "sales_document_lines"))
                return null;
            var partyFilter = string.IsNullOrWhiteSpace(partyCode)
                ? "" : "AND d.party_code = @party";
            using var lastSale = Create($"""
                SELECT l.unit_price
                FROM sales_document_lines l
                JOIN sales_documents d ON d.doc_id = l.doc_id
                WHERE d.company_id IN ({inList}) AND d.status = 'Posted'
                  AND d.doc_kind IN ('SAL', 'POS') AND l.item_id = @mat
                  AND l.unit_price > 0 {partyFilter}
                ORDER BY d.doc_date DESC, d.doc_id DESC
                LIMIT 1
                """);
            Add(lastSale, "@mat", resolvedId);
            if (!string.IsNullOrWhiteSpace(partyCode))
                Add(lastSale, "@party", partyCode.Trim());
            return ReadPrice(lastSale.ExecuteScalar());
        }

        // Last purchase from supplier: latest posted purchase line,
        // scoped to the supplier when supplied; the stored
        // last_purchase_cost is the fallback.
        if (level.Equals("LastSupplierPurchase", StringComparison.OrdinalIgnoreCase)
            || level.Equals("LastPurchase", StringComparison.OrdinalIgnoreCase))
        {
            if (PartyLedger.TableExists(connection, transaction, provider, "purchase_document_lines"))
            {
                var partyFilter = string.IsNullOrWhiteSpace(partyCode)
                    ? "" : "AND d.party_code = @party";
                using var lastBuy = Create($"""
                    SELECT l.unit_price
                    FROM purchase_document_lines l
                    JOIN purchase_documents d ON d.doc_id = l.doc_id
                    WHERE d.company_id IN ({inList}) AND d.status = 'Posted'
                      AND l.item_id = @mat AND l.unit_price > 0 {partyFilter}
                    ORDER BY d.doc_date DESC, d.doc_id DESC
                    LIMIT 1
                    """);
                Add(lastBuy, "@mat", resolvedId);
                if (!string.IsNullOrWhiteSpace(partyCode))
                    Add(lastBuy, "@party", partyCode.Trim());
                if (ReadPrice(lastBuy.ExecuteScalar()) is > 0m and var bought)
                    return bought;
            }
            if (!IsDefaultUnit()) return null;
            using var last = Create($"SELECT last_purchase_cost FROM items WHERE company_id IN ({inList}) AND item_id = @mat AND {notDeleted} LIMIT 1");
            Add(last, "@mat", resolvedId);
            return ReadPrice(last.ExecuteScalar());
        }

        // Cost: the selected unit's own stored value (units_json)
        // wins, then the card column (default unit only), then
        // avg/standard cost as the fallback.
        if (level.Equals("Cost", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadUnitPrice("PriceCost") is > 0m and var unitCost)
                return unitCost;
            if (!IsDefaultUnit()) return null;
            if (PartyLedger.ColumnExists(connection, transaction, provider, "items", "price_cost"))
            {
                using var cardCost = Create($"SELECT price_cost FROM items WHERE company_id IN ({inList}) AND item_id = @mat AND {notDeleted} LIMIT 1");
                Add(cardCost, "@mat", resolvedId);
                if (ReadPrice(cardCost.ExecuteScalar()) is > 0m and var storedCost)
                    return storedCost;
            }
            using var cost = Create($"SELECT CASE WHEN COALESCE(avg_cost, 0) > 0 THEN avg_cost ELSE standard_cost END FROM items WHERE company_id IN ({inList}) AND item_id = @mat AND {notDeleted} LIMIT 1");
            Add(cost, "@mat", resolvedId);
            return ReadPrice(cost.ExecuteScalar());
        }

        var listLevels = level.Equals("Purchase", StringComparison.OrdinalIgnoreCase)
            ? new[] { "PURCHASE", "BUYING", "BUY", "PURCHASEPRICE" }
            : level.Equals("HalfWholesale", StringComparison.OrdinalIgnoreCase)
                ? new[] { "HALFWHOLESALE", "HALF-WHOLESALE", "HALF WHOLESALE" }
                : new[] { level.ToUpperInvariant() };

        if (PartyLedger.TableExists(connection, transaction, provider, "item_price_list"))
        {
            using var list = Create($"""
                SELECT price FROM item_price_list
                WHERE company_id IN ({inList}) AND item_id = @mat
                  AND UPPER(REPLACE(REPLACE(price_level, '-', ''), ' ', '')) IN ({string.Join(", ", listLevels.Select((_, i) => $"@level{i}"))})
                  AND (valid_from IS NULL OR valid_from = '' OR valid_from <= @date)
                  AND (valid_to IS NULL OR valid_to = '' OR valid_to >= @date)
                  AND (unit_name IS NULL OR unit_name = '' OR unit_name = @unit)
                  AND (currency IS NULL OR currency = '' OR @currency = '' OR currency = @currency)
                AND price > 0
                ORDER BY valid_from DESC
                LIMIT 1
                """);
            Add(list, "@mat", resolvedId);
            for (var i = 0; i < listLevels.Length; i++)
                Add(list, $"@level{i}", listLevels[i].Replace("-", string.Empty).Replace(" ", string.Empty));
            Add(list, "@date", date);
            Add(list, "@unit", unit?.Trim() ?? string.Empty);
            Add(list, "@currency", currency?.Trim() ?? string.Empty);
            var listed = ReadPrice(list.ExecuteScalar());
            if (listed is not null) return listed;
        }

        var unitProperty = level.ToUpperInvariant() switch
        {
            "SALE" => "PriceSale",
            "PURCHASE" => "PricePurchase",
            "HALFWHOLESALE" => "PriceHalfWholesale",
            "WHOLESALE" => "PriceWholesale",
            "SPECIAL" => "PriceSpecial",
            _ => null
        };
        if (unitProperty is not null)
        {
            var unitPrice = ReadUnitPrice(unitProperty);
            if (unitPrice is not null) return unitPrice;
        }

        var column = level.ToUpperInvariant() switch
        {
            "SALE" => "price_list",
            "WHOLESALE" => "price_wholesale",
            "SPECIAL" => "price_special",
            _ => null
        };
        if (column is null || !IsDefaultUnit()) return null;
        using var card = Create($"SELECT {column} FROM items WHERE company_id IN ({inList}) AND item_id = @mat AND {notDeleted} LIMIT 1");
        Add(card, "@mat", resolvedId);
        return ReadPrice(card.ExecuteScalar());
    }

    /// <summary>
    /// BXGY line expansion (W7a): for every PAID line, resolves the
    /// item's bonus rule and appends the earned free quantity as a
    /// zero-price companion line (same item, or bonus_item_code's
    /// item when set). A zero-price line moves stock and COGS
    /// through the normal posting paths at zero revenue — verified
    /// against StkPost/StockValuationEngine, which value issues from
    /// the balance, never from the selling price. Pre-existing
    /// zero-price companion lines for a paid item are dropped and
    /// regenerated, so re-saving a reloaded document never doubles the
    /// free quantity. Lines of bonus items that differ from the
    /// paid item keep their own (zero) price and earn nothing.
    /// </summary>
    public IReadOnlyList<CommercialLineDraft> ExpandBonusLines(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string? partyCode, IReadOnlyList<CommercialLineDraft> lines, string? asOfDate = null,
        string channel = "ALL")
    {
        var paidItems = new HashSet<long>(lines
            .Where(l => l.ItemId is > 0 && l.UnitPrice > 0m)
            .Select(l => l.ItemId!.Value));
        var kept = lines
            .Where(l => !(l.UnitPrice == 0m
                && ((l.ItemId is > 0 && paidItems.Contains(l.ItemId.Value))
                    || GroupPromotionMath.IsGeneratedGiftDescription(l.Description))))
            .ToList();
        var result = new List<CommercialLineDraft>(kept);
        foreach (var line in kept)
        {
            if (line.ItemId is not > 0 || line.UnitPrice <= 0m || line.Qty <= 0m)
                continue;
            // Caller channel + whole-document lines: channel-scoped
            // and mixed-group (qty_mode GROUP) gift rules must fire at
            // save exactly as they did at line entry.
            var resolution = Resolve(connection, transaction, provider, companyKey,
                partyCode, line.ItemId.Value, line.ItemCode, line.Qty, line.Unit,
                asOfDate: asOfDate, channel: channel,
                documentLines: kept.Where(l => l.ItemId is > 0 && l.UnitPrice > 0m)
                    .Select(l => (l.ItemId!.Value, l.Qty)).ToList());
            if (resolution.BonusFreeQty <= 0m)
                continue;
            long? bonusId = line.ItemId;
            var bonusCode = line.ItemCode;
            var bonusName = line.Description;
            var bonusUnit = line.Unit;
            if (resolution.BonusItemCode is { } otherCode
                && !string.Equals(otherCode, line.ItemCode, StringComparison.OrdinalIgnoreCase))
            {
                var bonusItem = ResolveItemInfo(connection, transaction, provider, companyKey, otherCode);
                if (bonusItem is null)
                    continue; // Bonus item card missing: no free line rather than a broken one.
                bonusId = bonusItem.Value.Id;
                bonusCode = otherCode;
                bonusName = bonusItem.Value.Name;
                if (!string.IsNullOrWhiteSpace(bonusItem.Value.Unit))
                    bonusUnit = bonusItem.Value.Unit;
            }
            var giftDescription = resolution.PromotionTitle is { Length: > 0 } title
                ? $"{bonusName} (Promotion: {title})"
                : $"{bonusName} (Bonus)";
            result.Add(new CommercialLineDraft(
                bonusId, bonusCode, giftDescription, bonusUnit,
                resolution.BonusFreeQty, 0m, 0m, line.TaxRate, line.WarehouseId, line.SourceLineNo));
        }
        return result;
    }

    private static (long Id, string Name, string Unit)? ResolveItemInfo(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string itemCode)
    {
        var isPg = IsPg(provider);
        var keys = CompanyKeys(connection, transaction, provider, companyKey);
        var inList = string.Join(", ", keys.Select((_, i) => $"@co{i}"));
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = $"""
            SELECT item_id,
                   COALESCE(NULLIF(pos_name, ''), NULLIF(name_en, ''), NULLIF(name, ''), code),
                   COALESCE(default_unit, unit1, '')
            FROM items
            WHERE company_id IN ({inList}) AND code = @code
              AND {(isPg ? "is_deleted = FALSE" : "is_deleted = 0")}
            LIMIT 1
            """;
        for (var i = 0; i < keys.Count; i++)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = $"@co{i}";
            p.Value = keys[i];
            cmd.Parameters.Add(p);
        }
        var cp = cmd.CreateParameter();
        cp.ParameterName = "@code";
        cp.Value = itemCode;
        cmd.Parameters.Add(cp);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return (
            Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
            Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? itemCode,
            Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty);
    }

    internal static bool IsPg(string provider)
        => provider.Trim().ToLowerInvariant() is "postgres" or "postgresql" or "npgsql";

    /// <summary>The company's own keys (code + the key the caller passed,
    /// e.g. its Guid form) — the PartyCreditGuard dual-key pattern.</summary>
    internal static List<string> CompanyKeys(
        DbConnection connection, DbTransaction? transaction, string provider, string companyKey)
    {
        var keys = new List<string>();
        if (string.IsNullOrWhiteSpace(companyKey))
            return keys;

        var key = companyKey.Trim();
        var code = PartyLedger.ResolveCompanyCode(connection, transaction, provider, key);
        if (!string.IsNullOrWhiteSpace(code))
            keys.Add(code);
        if (!keys.Contains(key, StringComparer.OrdinalIgnoreCase))
            keys.Add(key);

        // Company-scoped operational tables do not all store the same key:
        // legacy/master tables use company_code while newer document tables
        // carry companies.company_id (Guid). A caller that only has the
        // company code must still resolve both keys or chain rollups silently
        // miss posted documents stored under the Guid.
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT CAST(company_id AS TEXT)
            FROM companies
            WHERE company_code = @code OR CAST(company_id AS TEXT) = @key
            LIMIT 1
            """;
        var codeParameter = command.CreateParameter();
        codeParameter.ParameterName = "@code";
        codeParameter.Value = code;
        command.Parameters.Add(codeParameter);
        var keyParameter = command.CreateParameter();
        keyParameter.ParameterName = "@key";
        keyParameter.Value = key;
        command.Parameters.Add(keyParameter);
        var companyId = command.ExecuteScalar();
        if (companyId is not null and not DBNull)
        {
            var id = Convert.ToString(companyId, CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(id) &&
                !keys.Contains(id, StringComparer.OrdinalIgnoreCase))
                keys.Add(id);
        }

        return keys;
    }

    private static string? ScalarText(
        Func<string, DbCommand> create, Action<DbCommand> addKeys, string sql, Action<DbCommand> bind)
    {
        using var command = create(sql);
        addKeys(command);
        bind(command);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Minimum-price / margin / discount enforcement (sales cycle W7a, spec
/// §12 hard rule). Runs inside the caller's posting/save transaction at
/// every seam that persists a sales invoice or sales order:
/// CommercialDocumentRepository (chain SAL save + post),
/// OrderDocumentRepository (SO save + post) and InvRepo (native SAL
/// save + post). A item with a limit unset (0/NULL) is never
/// enforced, so pre-W7a documents and fixtures are unaffected.
///
/// Per line, on the NET unit price (unit price after line discount):
///   (net − cost) / net &lt; margin_target_pct    → SAL-7019
/// (The minimum price type was deleted by Man 2026-12-24; the
/// margin and discount rules remain.)
///   discount_pct &gt; discount_max_pct          → SAL-7020
/// Cost is the valuation fallback chain (balance average, card
/// avg_cost, last purchase, standard — the StockValuationEngine order).
/// Bonus-free lines (unit price 0 by construction) are exempt from the
/// price and margin rules; their cost still posts as COGS at zero
/// revenue through the normal stock path. A breach throws AppError
/// unless the override context carries the matching permission, in
/// which case an spr_price_overrides audit row is written instead.
/// </summary>
public static class SalesPriceGuard
{
    public static void Validate(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string docKind, string? docNo, long? docId,
        IReadOnlyList<PriceGuardLine> lines, PriceOverrideContext? overrides)
    {
        if (lines.Count == 0 || string.IsNullOrWhiteSpace(companyKey))
            return;
        var isPg = SalesPriceResolver.IsPg(provider);
        var notDeleted = isPg ? "is_deleted = FALSE" : "is_deleted = 0";
        var keys = SalesPriceResolver.CompanyKeys(connection, transaction, provider, companyKey);
        if (keys.Count == 0)
            return;
        var inList = string.Join(", ", keys.Select((_, i) => $"@co{i}"));

        DbCommand Create(string sql)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command;
        }

        void Add(DbCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        void Audit(PriceGuardLine line, string ruleCode, decimal limit, decimal actual)
        {
            if (!PartyLedger.TableExists(connection, transaction, provider, "spr_price_overrides"))
                return;
            using var audit = Create("""
                INSERT INTO spr_price_overrides
                    (id, company_id, doc_kind, doc_no, doc_id, line_no, item_id, item_code,
                     rule_code, limit_value, actual_value, unit_price, discount_pct, actor)
                VALUES (@id, @co, @dk, @dn, @doc, @line, @mat, @matCode, @rule, @limit, @actual, @price, @disc, @actor)
                """);
            Add(audit, "@id", Guid.NewGuid().ToString("D"));
            Add(audit, "@co", keys[0]);
            Add(audit, "@dk", (object?)docKind ?? DBNull.Value);
            Add(audit, "@dn", (object?)docNo ?? DBNull.Value);
            Add(audit, "@doc", (object?)docId ?? DBNull.Value);
            Add(audit, "@line", line.LineNo);
            Add(audit, "@mat", (object?)line.ItemId ?? DBNull.Value);
            Add(audit, "@matCode", (object?)line.ItemCode ?? DBNull.Value);
            Add(audit, "@rule", ruleCode);
            Add(audit, "@limit", limit);
            Add(audit, "@actual", actual);
            Add(audit, "@price", line.UnitPrice);
            Add(audit, "@disc", line.DiscountPct);
            Add(audit, "@actor", overrides!.Actor.Trim());
            audit.ExecuteNonQuery();
        }

        void Breach(PriceGuardLine line, string ruleCode, decimal limit, decimal actual,
            bool priceRule, string message)
        {
            var authorized = overrides is not null
                && !string.IsNullOrWhiteSpace(overrides.Actor)
                && (priceRule ? overrides.PriceOverride : overrides.DiscountOverride);
            if (authorized)
            {
                Audit(line, ruleCode, limit, actual);
                return;
            }
            throw new AppError(ruleCode, message,
                line.ItemCode ?? line.ItemId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                limit.ToString(CultureInfo.InvariantCulture),
                actual.ToString(CultureInfo.InvariantCulture));
        }

        // BXGY companion lines: a zero-price line for a item that
        // also has a PAID line in the same document is a bonus-free
        // line by construction (the resolver's free quantity is added
        // as a zero-price line) — exempt from price/margin rules.
        var paidItems = new HashSet<long>(lines
            .Where(l => l.ItemId is > 0 && l.UnitPrice > 0m)
            .Select(l => l.ItemId!.Value));

        foreach (var line in lines)
        {
            if (line.ItemId is not > 0)
                continue;
            var isBonusFree = line.IsBonusFree
                || (line.UnitPrice == 0m && paidItems.Contains(line.ItemId.Value));
            decimal marginTarget = 0m, discountMax = 0m;
            decimal avgCost = 0m, lastPurchase = 0m, standardCost = 0m, cardCost = 0m;
            var isService = false;
            using (var card = Create($"""
                SELECT margin_target_pct, discount_max_pct, avg_cost, last_purchase_cost, standard_cost, cost,
                       is_service, is_stocked, item_type
                FROM items
                WHERE company_id IN ({inList}) AND item_id = @mat AND {notDeleted}
                LIMIT 1
                """))
            {
                for (var i = 0; i < keys.Count; i++)
                    Add(card, $"@co{i}", keys[i]);
                Add(card, "@mat", line.ItemId.Value);
                using var reader = card.ExecuteReader();
                if (!reader.Read())
                    continue;
                decimal Col(int i) => reader.IsDBNull(i) ? 0m : Convert.ToDecimal(reader.GetValue(i), CultureInfo.InvariantCulture);
                marginTarget = Col(0); discountMax = Col(1);
                avgCost = Col(2); lastPurchase = Col(3); standardCost = Col(4); cardCost = Col(5);
                // Service item (Man 2026-12-23): price editable free
                // or paid (free delivery), no stock — exempt from
                // the margin rule.
                isService = (!reader.IsDBNull(6) && Convert.ToBoolean(reader.GetValue(6), CultureInfo.InvariantCulture))
                    || (!reader.IsDBNull(7) && !Convert.ToBoolean(reader.GetValue(7), CultureInfo.InvariantCulture))
                    || string.Equals(reader.IsDBNull(8) ? "" : Convert.ToString(reader.GetValue(8), CultureInfo.InvariantCulture),
                        "service", StringComparison.OrdinalIgnoreCase);
            }
            if (marginTarget <= 0m && discountMax <= 0m)
                continue;

            var net = line.UnitPrice * (1m - line.DiscountPct / 100m);

            if (!isService && !isBonusFree && marginTarget > 0m)
            {
                var cost = CurrentCost(connection, transaction, provider, keys, line.ItemId.Value,
                    avgCost, lastPurchase, standardCost, cardCost);
                if (cost > 0m)
                {
                    // A zero/negative net price against a real cost is a
                    // -100% (or worse) margin: always below any target.
                    var margin = net > 0m ? (net - cost) / net * 100m : -100m;
                    if (margin < marginTarget)
                        Breach(line, ErrorCodes.MarginBelowMinimum, marginTarget, margin, priceRule: true,
                            $"Line {line.LineNo}: realized margin {margin:0.##}% is below the item target {marginTarget}%.");
                }
            }

            if (discountMax > 0m && line.DiscountPct > discountMax)
                Breach(line, ErrorCodes.DiscountExceedsLimit, discountMax, line.DiscountPct, priceRule: false,
                    $"Line {line.LineNo}: discount {line.DiscountPct}% exceeds the item maximum {discountMax}%.");
        }
    }

    /// <summary>
    /// The ONE current-cost read behind the guard's margin rule,
    /// exposed for READ-ONLY consumers (W5 live margin on InvoiceWin):
    /// the valuation fallback chain (balance average, card avg_cost,
    /// last purchase, standard, card cost — the StockValuationEngine
    /// order). Returns 0 when the item is unknown to the company or
    /// carries no cost anywhere; callers treat 0 as "cost unavailable",
    /// never as a real zero cost.
    /// </summary>
    public static decimal GetCurrentCost(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, long itemId)
    {
        if (itemId <= 0 || string.IsNullOrWhiteSpace(companyKey))
            return 0m;
        var isPg = SalesPriceResolver.IsPg(provider);
        var notDeleted = isPg ? "is_deleted = FALSE" : "is_deleted = 0";
        var keys = SalesPriceResolver.CompanyKeys(connection, transaction, provider, companyKey);
        if (keys.Count == 0)
            return 0m;
        var inList = string.Join(", ", keys.Select((_, i) => $"@co{i}"));
        decimal avgCost = 0m, lastPurchase = 0m, standardCost = 0m, cardCost = 0m;
        using var card = connection.CreateCommand();
        card.Transaction = transaction;
        card.CommandText = $"""
            SELECT avg_cost, last_purchase_cost, standard_cost, cost
            FROM items
            WHERE company_id IN ({inList}) AND item_id = @mat AND {notDeleted}
            LIMIT 1
            """;
        for (var i = 0; i < keys.Count; i++)
        {
            var p = card.CreateParameter();
            p.ParameterName = $"@co{i}";
            p.Value = keys[i];
            card.Parameters.Add(p);
        }
        var mp = card.CreateParameter();
        mp.ParameterName = "@mat";
        mp.Value = itemId;
        card.Parameters.Add(mp);
        using var reader = card.ExecuteReader();
        if (!reader.Read())
            return 0m;
        decimal Col(int i) => reader.IsDBNull(i) ? 0m : Convert.ToDecimal(reader.GetValue(i), CultureInfo.InvariantCulture);
        avgCost = Col(0); lastPurchase = Col(1); standardCost = Col(2); cardCost = Col(3);
        return CurrentCost(connection, transaction, provider, keys, itemId,
            avgCost, lastPurchase, standardCost, cardCost);
    }

    /// <summary>Async wrapper for the async repositories (sync ADO inside
    /// the caller's transaction, the PartyCreditGuard pattern).</summary>
    public static Task ValidateAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string docKind, string? docNo, long? docId,
        IReadOnlyList<PriceGuardLine> lines, PriceOverrideContext? overrides,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(connection, transaction, provider, companyKey, docKind, docNo, docId, lines, overrides);
        return Task.CompletedTask;
    }

    private static decimal CurrentCost(
        DbConnection connection, DbTransaction transaction, string provider,
        IReadOnlyList<string> keys, long itemId,
        decimal avgCost, decimal lastPurchase, decimal standardCost, decimal cardCost)
    {
        var isPg = SalesPriceResolver.IsPg(provider);
        var notDeleted = isPg ? "is_deleted = FALSE" : "is_deleted = 0";
        var inList = string.Join(", ", keys.Select((_, i) => $"@co{i}"));
        using var balance = connection.CreateCommand();
        balance.Transaction = transaction;
        // The engine's adoption rule: a balance row carrying quantity
        // and an average but a zero stock_value is valued qty x average.
        balance.CommandText = $"""
            SELECT COALESCE(SUM(CASE WHEN stock_value > 0 THEN stock_value ELSE available_qty * average_cost END), 0),
                   COALESCE(SUM(available_qty), 0)
            FROM item_stock_balances
            WHERE company_id IN ({inList}) AND item_id = @mat AND {notDeleted}
            """;
        for (var i = 0; i < keys.Count; i++)
        {
            var p = balance.CreateParameter();
            p.ParameterName = $"@co{i}";
            p.Value = keys[i];
            balance.Parameters.Add(p);
        }
        var mp = balance.CreateParameter();
        mp.ParameterName = "@mat";
        mp.Value = itemId;
        balance.Parameters.Add(mp);
        using var reader = balance.ExecuteReader();
        if (reader.Read())
        {
            var value = reader.IsDBNull(0) ? 0m : Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture);
            var qty = reader.IsDBNull(1) ? 0m : Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
            if (qty > 0m && value > 0m)
                return value / qty;
        }
        if (avgCost > 0m) return avgCost;
        if (lastPurchase > 0m) return lastPurchase;
        if (standardCost > 0m) return standardCost;
        return cardCost;
    }
}

/// <summary>
/// Master price-change audit (W7a): writes spr_price_history rows
/// (old → new, actor, timestamp) for item card prices,
/// item_price_list prices and customer_prices. Called by the save
/// seams that write those masters (MatRepo.Save, DefinitionRepository
/// customer_prices saves); a no-op when the table is absent (pre-099
/// database) or the value did not change.
/// </summary>
public static class SalesPriceHistory
{
    public static void Record(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string sourceKind, string sourceKey, string fieldName,
        decimal? oldValue, decimal? newValue, string actor)
    {
        if (oldValue == newValue || string.IsNullOrWhiteSpace(actor))
            return;
        if (!PartyLedger.TableExists(connection, transaction, provider, "spr_price_history"))
            return;
        var keys = SalesPriceResolver.CompanyKeys(connection, transaction, provider, companyKey);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO spr_price_history
                (id, company_id, source_kind, source_key, field_name, old_value, new_value, actor)
            VALUES (@id, @co, @kind, @key, @field, @old, @new, @actor)
            """;
        void Add(string name, object value)
        {
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            cmd.Parameters.Add(parameter);
        }
        Add("@id", Guid.NewGuid().ToString("D"));
        Add("@co", keys.Count > 0 ? keys[0] : companyKey.Trim());
        Add("@kind", sourceKind);
        Add("@key", sourceKey);
        Add("@field", fieldName);
        Add("@old", (object?)oldValue ?? DBNull.Value);
        Add("@new", (object?)newValue ?? DBNull.Value);
        Add("@actor", actor.Trim());
        cmd.ExecuteNonQuery();
    }
}

/// <summary>One bulk-reprice preview row with the item identity the
/// applying transaction needs.</summary>
public sealed record BulkRepricePreviewRow(long ItemId, RepriceChange Change);

/// <summary>
/// Bulk repricing persistence (Phenix P1 mat_reprice_det, migration
/// 224): scope = class_code or group_code (blank = all live items),
/// one whitelisted price column per run. Apply is one transaction:
/// re-read, preview with the pure BulkReprice engine, update only
/// unblocked changed cells, write reprice_batches/lines plus a
/// spr_price_history row per cell (actor/date/origin = batch id).
/// Rollback restores the latest Applied batch only when every cell
/// still holds the batch's new price, so a later manual edit is
/// never silently overwritten.
/// </summary>
public sealed class BulkRepriceRepository
{
    private static readonly string[] PriceFields =
        { "price_list", "price_wholesale", "price_special" };

    private readonly string _provider;
    private readonly string _connectionString;

    public BulkRepriceRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = provider.Trim().ToLowerInvariant() switch
        {
            "sqlite" or "sqlite3" => "SQLite",
            "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
            _ => throw new NotSupportedException($"Unsupported database provider '{provider}'.")
        };
        _connectionString = connectionString;
    }

    private string NotDeleted => _provider == "PostgreSQL" ? "COALESCE(is_deleted, false) = false" : "COALESCE(is_deleted, 0) = 0";
    private string NowExpr => _provider == "PostgreSQL" ? "now()" : "datetime('now')";

    private DbConnection CreateConnection() => _provider == "SQLite"
        ? new Microsoft.Data.Sqlite.SqliteConnection(_connectionString)
        : new GuardedPgConnection(_connectionString);

    private static string Field(string priceField)
    {
        var field = priceField.Trim().ToLowerInvariant();
        if (!PriceFields.Contains(field))
            throw new InvalidOperationException(
                $"Bulk reprice field must be one of: {string.Join(", ", PriceFields)}.");
        return field;
    }

    private async Task<List<BulkRepricePreviewRow>> ReadPreviewAsync(
        DbConnection connection, DbTransaction? transaction, string companyId,
        string? scope, string field, RepriceMode mode, decimal value, decimal roundStep,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"SELECT item_id, code, {field}, price_cost, cost, avg_cost FROM items " +
            $"WHERE company_id = @company AND {NotDeleted} " +
            "AND (@scope = '' OR class_code = @scope OR group_code = @scope) ORDER BY code";
        Add(command, "@company", companyId.Trim());
        Add(command, "@scope", scope?.Trim() ?? string.Empty);
        var rows = new List<(long Id, RepriceRow Row)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            decimal Dec(int i) => reader.IsDBNull(i) ? 0m
                : Convert.ToDecimal(reader.GetValue(i), CultureInfo.InvariantCulture);
            var cost = Dec(3) > 0m ? Dec(3) : Dec(4) > 0m ? Dec(4) : Dec(5);
            rows.Add((Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                new RepriceRow(
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                    string.Empty, field, Dec(2), cost)));
        }
        var changes = BulkReprice.Preview(rows.Select(r => r.Row), mode, value, roundStep);
        return rows.Zip(changes, (r, c) => new BulkRepricePreviewRow(r.Id, c)).ToList();
    }

    public async Task<IReadOnlyList<BulkRepricePreviewRow>> PreviewAsync(
        string companyId, string? scope, string priceField, RepriceMode mode,
        decimal value, decimal roundStep, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadPreviewAsync(connection, null, companyId, scope,
            Field(priceField), mode, value, roundStep, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Applies unblocked changed cells atomically; returns
    /// the batch id. Refuses when nothing would change.</summary>
    public async Task<Guid> ApplyAsync(
        string companyId, string? scope, string priceField, RepriceMode mode,
        decimal value, decimal roundStep, string actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actor))
            throw new InvalidOperationException("A current user is required for audited writes.");
        var field = Field(priceField);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var preview = await ReadPreviewAsync(connection, transaction, companyId,
                scope, field, mode, value, roundStep, cancellationToken).ConfigureAwait(false);
            var apply = preview.Where(p => !p.Change.Blocked && p.Change.Delta != 0m).ToList();
            if (apply.Count == 0)
                throw new InvalidOperationException("Bulk reprice would change no price (all rows blocked or unchanged).");
            var batchId = Guid.NewGuid();
            await using (var batch = connection.CreateCommand())
            {
                batch.Transaction = transaction;
                batch.CommandText =
                    "INSERT INTO reprice_batches (id, company_id, mode, value, round_step, price_field, scope, status, applied_by) " +
                    "VALUES (@id, @company, @mode, @value, @step, @field, @scope, 'Applied', @actor)";
                Add(batch, "@id", FormatGuid(batchId));
                Add(batch, "@company", companyId.Trim());
                Add(batch, "@mode", mode.ToString());
                Add(batch, "@value", value);
                Add(batch, "@step", roundStep);
                Add(batch, "@field", field);
                Add(batch, "@scope", scope?.Trim() ?? string.Empty);
                Add(batch, "@actor", actor.Trim());
                await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            foreach (var row in apply)
            {
                await using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText =
                    $"UPDATE items SET {field} = @new WHERE company_id = @company AND item_id = @id AND {field} = @old";
                Add(update, "@new", row.Change.NewPrice);
                Add(update, "@company", companyId.Trim());
                Add(update, "@id", row.ItemId);
                Add(update, "@old", row.Change.Row.OldPrice);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException(
                        $"Item '{row.Change.Row.ItemCode}' price changed during bulk reprice; nothing was applied.");
                await using var line = connection.CreateCommand();
                line.Transaction = transaction;
                line.CommandText =
                    "INSERT INTO reprice_batch_lines (id, batch_id, company_id, item_id, item_code, price_field, old_price, new_price) " +
                    "VALUES (@id, @batch, @company, @item, @code, @field, @old, @new)";
                Add(line, "@id", FormatGuid(Guid.NewGuid()));
                Add(line, "@batch", FormatGuid(batchId));
                Add(line, "@company", companyId.Trim());
                Add(line, "@item", row.ItemId);
                Add(line, "@code", row.Change.Row.ItemCode);
                Add(line, "@field", field);
                Add(line, "@old", row.Change.Row.OldPrice);
                Add(line, "@new", row.Change.NewPrice);
                await line.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                SalesPriceHistory.Record(connection, transaction, _provider, companyId,
                    "Item", row.Change.Row.ItemCode, field,
                    row.Change.Row.OldPrice, row.Change.NewPrice, actor.Trim());
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return batchId;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Rolls back the latest Applied batch; returns its id,
    /// or null when no applied batch exists.</summary>
    public async Task<Guid?> RollbackLastAsync(
        string companyId, string actor, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actor))
            throw new InvalidOperationException("A current user is required for audited writes.");
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Guid batchId;
            string field;
            await using (var find = connection.CreateCommand())
            {
                find.Transaction = transaction;
                find.CommandText =
                    "SELECT id, price_field FROM reprice_batches WHERE company_id = @company " +
                    "AND status = 'Applied' ORDER BY applied_at DESC, id DESC LIMIT 1";
                Add(find, "@company", companyId.Trim());
                await using var reader = await find.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    return null;
                }
                batchId = Guid.Parse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
                field = Field(Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty);
            }
            var lines = new List<(long ItemId, string Code, decimal Old, decimal New)>();
            await using (var read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText =
                    "SELECT item_id, item_code, old_price, new_price FROM reprice_batch_lines " +
                    "WHERE company_id = @company AND batch_id = @batch";
                Add(read, "@company", companyId.Trim());
                Add(read, "@batch", FormatGuid(batchId));
                await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    lines.Add((
                        Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                        Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                        Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture),
                        Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture)));
            }
            foreach (var line in lines)
            {
                await using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText =
                    $"UPDATE items SET {field} = @old WHERE company_id = @company AND item_id = @id AND {field} = @new";
                Add(update, "@old", line.Old);
                Add(update, "@company", companyId.Trim());
                Add(update, "@id", line.ItemId);
                Add(update, "@new", line.New);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException(
                        $"Item '{line.Code}' price changed after the batch; rollback refused, nothing was changed.");
                SalesPriceHistory.Record(connection, transaction, _provider, companyId,
                    "Item", line.Code, field, line.New, line.Old, actor.Trim());
            }
            await using (var mark = connection.CreateCommand())
            {
                mark.Transaction = transaction;
                mark.CommandText =
                    $"UPDATE reprice_batches SET status = 'RolledBack', rolled_back_by = @actor, rolled_back_at = {NowExpr} " +
                    "WHERE company_id = @company AND id = @batch AND status = 'Applied'";
                Add(mark, "@actor", actor.Trim());
                Add(mark, "@company", companyId.Trim());
                Add(mark, "@batch", FormatGuid(batchId));
                if (await mark.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Bulk reprice batch could not be marked rolled back.");
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return batchId;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private object FormatGuid(Guid value) => _provider == "PostgreSQL" ? value : value.ToString();

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
