namespace Portal.Application.Financial.Commissions;

public static class CommissionCalculator
{
    private static readonly HashSet<string> SpecialReceipts = ["100", "167", "168", "169", "170", "171"];
    private static readonly string[] Rolls = ["BOND", "TERMICO", "ROLLO", "ROLLOS", "ROLLOS PT", "ROLLOS CHANCE"];

    public static string[] AdvisorSuggestions(DateOnly month, CommissionInputs inputs)
    {
        var next = month.AddMonths(1);
        bool InMonth(DateOnly day) => day >= month && day < next;
        bool HasName(string value) => value.Length <= 160 && value.Any(char.IsLetter) &&
            !value.Any(ch => ch is >= '\u4e00' and <= '\u9fff');
        var invoices = inputs.Invoices.ToLookup(row => (row.Year, CommissionText.Number(row.Number)));
        var salesNames = inputs.Sales.Where(row => InMonth(row.Day))
            .Select(row => invoices[(row.Day.Year, CommissionText.Number(row.Number))]
                .Where(info => SameCustomer(row.Nit, row.Customer, info) && HasName(info.Advisor))
                .Select(info => info.Advisor.Trim()).DistinctBy(CommissionText.Key).Take(2).ToArray())
            .Where(names => names.Length == 1).Select(names => names[0]);
        return inputs.Receipts.Where(row => InMonth(row.Collected)).Select(row => row.Advisor)
            .Concat(inputs.CommercialSales.Where(row => InMonth(row.Day)).Select(row => row.Advisor))
            .Concat(salesNames).Select(name => name.Trim()).Where(HasName)
            .DistinctBy(CommissionText.Key).OrderBy(CommissionText.Key).ToArray();
    }

    public static void Validate(CommissionSettings? settings)
    {
        if (settings?.Advisors is not { Length: > 0 and <= 200 } advisors ||
            advisors.Any(advisor => advisor is null || string.IsNullOrWhiteSpace(advisor.Name) || advisor.Name.Length > 160 ||
                advisor.Aliases is null || advisor.Aliases.Length > 25 ||
                advisor.Aliases.Any(alias => string.IsNullOrWhiteSpace(alias) || alias.Length > 160) ||
                advisor.Target is < 0 or > 1_000_000_000_000_000m || advisor.Bands is null || advisor.Bands.Length > 150) ||
            advisors.Count(advisor => advisor.Chief) > 1)
            throw new CommissionException("Revisa los nombres, metas y la identificación de Jefatura Comercial.");

        var aliasGroups = advisors.SelectMany(advisor => advisor.Aliases.Append(advisor.Name)
            .Select(alias => (Alias: CommissionText.Key(alias), Advisor: CommissionText.Key(advisor.Name))));
        if (advisors.Select(advisor => CommissionText.Key(advisor.Name)).Distinct().Count() != advisors.Length ||
            aliasGroups.GroupBy(value => value.Alias).Any(group => group.Select(value => value.Advisor).Distinct().Count() > 1))
            throw new CommissionException("Un nombre o alias está asociado a más de un asesor.");

        foreach (var advisor in advisors)
        {
            if (advisor.Bands.Any(band => band is null || string.IsNullOrWhiteSpace(band.Line) || band.Line.Length > 120 ||
                band.Minimum is not (50 or 75) || new[] { band.OnTime, band.Early, band.Late, band.Final }
                    .Any(rate => rate is < 0 or > 100)) ||
                advisor.Bands.GroupBy(band => (Line(band.Line), band.Credit, band.Minimum)).Any(group => group.Count() > 1))
                throw new CommissionException("Revisa los tramos duplicados o porcentajes fuera de rango.");
        }
    }

    public static CommissionCalculation Calculate(DateOnly month, CommissionData data, IEnumerable<CommissionReceipt> history,
        IReadOnlyDictionary<string, DateOnly> settled, CommissionFile[] sources)
    {
        var next = month.AddMonths(1);
        var advisors = data.Settings.Advisors.SelectMany(advisor => advisor.Aliases.Append(advisor.Name)
            .Select(alias => (Name: CommissionText.Key(alias), Advisor: advisor)))
            .DistinctBy(item => item.Name).ToDictionary(item => item.Name, item => item.Advisor);
        string? Name(string value) => advisors.GetValueOrDefault(CommissionText.Key(value))?.Name
            ?? (string.IsNullOrWhiteSpace(value) || value == "." || value.Any(ch => ch is >= '\u4e00' and <= '\u9fff') ? null : value);
        var decisions = data.Decisions.ToDictionary(decision => decision.Key);
        var reviews = new List<CommissionReview>();
        var detail = new List<CommissionSaleDetail>();
        var claims = new HashSet<string>();
        var lines = new List<CommissionLine>();

        void Review(string key, string kind, string label, string description, IEnumerable<CommissionOrigin> origins, bool blocking)
        {
            reviews.Add(new(key, kind, label, description, origins.Distinct().ToArray(), blocking, decisions.GetValueOrDefault(key)));
        }

        var lookup = data.Inputs.Invoices.ToLookup(row => (row.Year, CommissionText.Number(row.Number)));
        var periodSales = data.Inputs.Sales.Where(row => row.Day >= month && row.Day < next).ToArray();
        foreach (var issue in data.Inputs.Issues)
            Review("origen:" + issue.Origin.Key, "Origen", $"Fila {issue.Origin.Row}", issue.Description,
                [issue.Origin], decisions.GetValueOrDefault("origen:" + issue.Origin.Key)?.Action != "excluir");
        if (periodSales.Length == 0 && data.Inputs.Sales.Length > 0)
            Review("mes:ventas", "Período", "Cuenta 4", "Cuenta 4 no contiene movimientos del mes seleccionado.",
                data.Inputs.Sales.Take(5).Select(row => row.Origin), true);
        var commercialInMonth = data.Inputs.CommercialSales.Where(row => row.Day >= month && row.Day < next).ToArray();
        var commercialAvailable = data.Inputs.Files.Any(file => file.Kinds.Contains("ventas")) &&
            (commercialInMonth.Length > 0 || data.Inputs.CommercialSales.Length == 0);
        if (!commercialAvailable && data.Inputs.Files.Any(file => file.Kinds.Contains("ventas")))
            Review("mes:comparacion", "Conciliación", "Ventas Mes", "El Excel comercial aportado corresponde a otro período.",
                data.Inputs.CommercialSales.Take(5).Select(row => row.Origin),
                decisions.GetValueOrDefault("mes:comparacion")?.Action != "aceptar");

        var repeatedSales = periodSales.GroupBy(row => new { row.Day, row.Type, row.Number, row.Company, row.Customer,
                row.Nit, row.Project, row.Account, row.Debits, row.Credits })
            .Where(group => group.Count() > 1)
            .SelectMany(group => group.Select(row => row.Origin.Key)).ToHashSet();
        foreach (var row in periodSales)
        {
            var key = "venta:" + row.Origin.Key;
            var decision = decisions.GetValueOrDefault(key);
            var candidates = lookup[(row.Day.Year, CommissionText.Number(row.Number))]
                .Where(info => SameCustomer(row.Nit, row.Customer, info)).ToArray();
            var names = candidates.Select(info => Name(info.Advisor)).OfType<string>().DistinctBy(CommissionText.Key).ToArray();
            var productLines = candidates.Select(info => Line(info.Line)).Where(line => line.Length > 0).Distinct().ToArray();
            var advisor = decision?.Action == "asignar" ? Name(decision.Advisor ?? "") : names.Length == 1 ? names[0] : null;
            var line = decision?.Line is { Length: > 0 } assigned ? Line(assigned) : productLines.Length == 1 ? productLines[0] : null;
            if (decision?.Action == "excluir")
            {
                detail.Add(new(row, advisor, line, "Excluida"));
                if (repeatedSales.Contains(row.Origin.Key) || names.Length != 1)
                    Review(key, "Venta", row.Number, "Movimiento excluido mediante revisión.", [row.Origin], false);
                continue;
            }
            var repeated = repeatedSales.Contains(row.Origin.Key) && decision?.Action is not ("aceptar" or "asignar");
            if (advisor is null || repeated)
                Review(key, "Venta", row.Number, advisor is null
                    ? "Asigna un asesor al movimiento. El cruce por factura falta o es ambiguo."
                    : "Hay movimientos contables idénticos. Confirma si la partida es válida.",
                    new[] { row.Origin }.Concat(candidates.Select(info => info.Origin)), true);
            detail.Add(new(row, advisor, line, advisor is null || repeated ? "Por revisar" : "Incluida"));
        }

        var salesByAdvisor = detail.Where(row => row.State == "Incluida" && row.Advisor is not null)
            .GroupBy(row => CommissionText.Key(row.Advisor))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Sale.Credits - row.Sale.Debits));
        var commercialByAdvisor = commercialInMonth.GroupBy(row => CommissionText.Key(Name(row.Advisor)))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Amount));
        var commercialNames = commercialInMonth.ToLookup(row => CommissionText.Key(Name(row.Advisor)));
        var mainNames = detail.Where(row => row.Advisor is not null).ToLookup(row => CommissionText.Key(row.Advisor));
        if (commercialAvailable)
        {
            foreach (var advisor in salesByAdvisor.Keys.Union(commercialByAdvisor.Keys))
            {
                var ledger = salesByAdvisor.GetValueOrDefault(advisor);
                var commercial = commercialByAdvisor.GetValueOrDefault(advisor);
                if (ledger == commercial && salesByAdvisor.ContainsKey(advisor) == commercialByAdvisor.ContainsKey(advisor)) continue;
                var key = "comparacion:" + advisor;
                Review(key, "Conciliación", mainNames[advisor].FirstOrDefault()?.Advisor ?? Name(commercialNames[advisor].First().Advisor)!,
                    $"Ventas netas de Cuenta 4: {ledger:N2}. Ventas Mes: {commercial:N2}.",
                    mainNames[advisor].Select(row => row.Sale.Origin).Concat(commercialNames[advisor].Select(row => row.Origin)),
                    decisions.GetValueOrDefault(key)?.Action != "aceptar");
            }
        }

        var current = data.Inputs.Receipts.Where(row => row.Collected >= month && row.Collected < next).ToArray();
        if (current.Length == 0 && data.Inputs.Receipts.Length > 0)
            Review("mes:recaudos", "Período", "COM003", "COM003 no contiene recaudos del mes seleccionado.",
                data.Inputs.Receipts.Take(5).Select(row => row.Origin), true);
        var allReceipts = history.Concat(data.Inputs.Receipts)
            .Where(row => row.Collected < next).ToLookup(row => row.InvoiceKey);
        var conflictedNumbers = allReceipts.SelectMany(group => group)
            .GroupBy(row => (row.Invoiced.Year, CommissionText.Number(row.Invoice)))
            .Where(group => group.Select(row => row.Invoiced).Distinct().Count() > 1).Select(group => group.Key).ToHashSet();
        var chief = data.Settings.Advisors.SingleOrDefault(advisor => advisor.Chief);
        foreach (var grouped in current.GroupBy(row => row.InvoiceKey))
        {
            var key = "factura:" + grouped.Key;
            var decision = decisions.GetValueOrDefault(key);
            var originals = allReceipts[grouped.Key].OrderBy(row => row.Collected).ThenBy(row => row.Receipt).ToArray();
            var receiptGroups = originals.GroupBy(row => (Date: row.Collected, Number: CommissionText.Key(row.Receipt))).ToArray();
            var receipts = receiptGroups.Select(group => group.Last()).ToArray();
            var head = grouped.First();
            var claimKey = $"{head.Invoiced:yyyy}:{CommissionText.Number(head.Invoice)}";
            var references = lookup[(head.Invoiced.Year, CommissionText.Number(head.Invoice))].ToArray();
            var candidates = references.Where(info => SameCustomer("", head.Customer, info)).ToArray();
            var differentCustomer = references.Length > 0 && candidates.Length == 0;
            if (candidates.Length == 0 && !string.IsNullOrWhiteSpace(head.Customer))
            {
                // The COM003 third party can be the payer. A unique cost record still
                // requires matching advisor or an explicit adjustment below.
                candidates = lookup[(head.Invoiced.Year, CommissionText.Number(head.Invoice))].ToArray();
            }
            var productLines = candidates.Select(info => Line(info.Line)).Where(line => line.Length > 0).Distinct().ToArray();
            var sourceAdvisors = originals.Select(row => Name(row.Advisor)).OfType<string>().DistinctBy(CommissionText.Key).ToArray();
            var costAdvisors = candidates.Select(row => Name(row.Advisor)).OfType<string>().DistinctBy(CommissionText.Key).ToArray();
            var advisor = decision?.Advisor is { Length: > 0 } overrideAdvisor ? Name(overrideAdvisor) :
                sourceAdvisors.Length == 1 ? sourceAdvisors[0] : null;
            var line = decision?.Line is { Length: > 0 } overrideLine ? Line(overrideLine) :
                productLines.Length == 1 ? productLines[0] : null;
            var identity = advisor is null ? null : advisors.GetValueOrDefault(CommissionText.Key(advisor));
            var sale = Math.Abs(head.Sale);
            var collected = decision?.AdjustedCollection ?? receipts.Sum(row => row.Amount);
            var totals = originals.Select(row => row.InvoiceTotal).OfType<decimal>().Distinct().ToArray();
            var required = decision?.Receivable ?? (totals.Length == 1 ? totals[0] : null);
            var reasons = new List<string>();
            var conflictingReceipts = receiptGroups.Any(group => group.Select(row =>
                (row.Amount, row.Due, row.Term, row.Sale, row.Customer, row.ReceiptDetail)).Distinct().Count() > 1);
            if (conflictingReceipts || receiptGroups.Any(group =>
                group.GroupBy(row => row.Origin.FileId).Any(file => file.Count() > 1)))
                reasons.Add("Hay partidas repetidas o contradictorias para la misma factura y RC.");
            if (conflictedNumbers.Contains((head.Invoiced.Year, CommissionText.Number(head.Invoice))) ||
                originals.Select(row => (row.Due, row.Term, row.Sale)).Distinct().Count() > 1 || totals.Length > 1)
                reasons.Add("La factura tiene fechas o valores inconsistentes.");
            if (differentCustomer) reasons.Add("El tercero de COM003 difiere del tercero del informe de Ventas y Costos.");
            if (originals.Any(row => Name(row.Advisor) is null) || sourceAdvisors.Length != 1 || (costAdvisors.Length > 0 &&
                (costAdvisors.Length != 1 || CommissionText.Key(costAdvisors[0]) != CommissionText.Key(advisor))))
                reasons.Add("El asesor o titular difiere entre los archivos.");
            if (originals.Any(row => SpecialReceipts.Contains(CommissionText.Number(row.Receipt).TrimStart('0'))))
                reasons.Add("El número de RC tiene una novedad.");
            if (originals.Any(NeedsReview))
                reasons.Add("Hay notas crédito, anticipos, cruces, reversos o importes de recaudo no positivos.");
            if (sale - collected < 0)
                reasons.Add("Saldo a facturar negativo en la referencia de la plantilla.");
            if (required is null or <= 0)
                reasons.Add("COM003 no acredita el total exigible. Confirma el total de la factura y contrástalo con sus recaudos.");
            if (required > 0 && collected > required)
                reasons.Add("El recaudo supera el total exigible.");
            var conditions = originals.Select(row => row.Credit).OfType<bool>().Distinct().ToArray();
            bool? isCredit = decision?.Credit ?? (conditions.Length == 1 ? conditions[0] :
                conditions.Length == 0 && head.Term != 1 ? head.Term > 0 : null);
            var state = "Por revisar";
            DateOnly? paidOn = null;
            decimal? attainment = identity is { Target: > 0 } ? salesByAdvisor.GetValueOrDefault(CommissionText.Key(identity.Name)) / identity.Target : null;
            int? days = null;
            decimal? rate = null;
            decimal commission = 0, chiefCommission = 0;
            string? rule = null;
            if (settled.TryGetValue(claimKey, out var existingMonth) && existingMonth != month)
            {
                state = "Liquidada en otro período";
                reasons.Add($"La factura ya se liquidó en {existingMonth:yyyy-MM}.");
                Review(key, "Recaudo", head.Invoice, string.Join(" ", reasons), originals.Select(row => row.Origin),
                    decision?.Action != "aceptar");
            }
            else if (decision?.Action is "excluir" or "pendiente")
            {
                state = decision.Action == "excluir" ? "No aplica" : "Pago pendiente";
                Review(key, "Recaudo", head.Invoice, string.Join(" ", reasons.DefaultIfEmpty("Clasificación revisada.")),
                    originals.Select(row => row.Origin), false);
            }
            else
            {
                if (required > 0 && collected >= required)
                    paidOn = decision?.SettledOn ?? PaidOn(receipts, required.Value);
                var critical = required is null or <= 0 || conflictingReceipts && decision?.AdjustedCollection is null ||
                    (decision?.AdjustedCollection is not null && paidOn is null && collected >= required);
                if (paidOn is not null && (paidOn < head.Invoiced || paidOn >= next))
                {
                    critical = true;
                    reasons.Add("La fecha de pago total está fuera del período o es anterior a la factura.");
                }

                if (paidOn is not null && paidOn < month)
                {
                    critical = true;
                    reasons.Add("El pago total ocurrió antes del mes seleccionado.");
                }
                if (paidOn is not null && paidOn >= month && paidOn < next)
                {
                    days = Math.Max(0, paidOn.Value.DayNumber - head.Due.DayNumber);
                    if (attainment is null || identity is null || line is null || isCredit is null)
                    {
                        critical = true;
                        reasons.Add("Verifica la línea, el asesor, su meta del mes y la condición de pago.");
                    }
                    else
                    {
                        var band = attainment < 0.50m ? 0 : attainment < 0.75m ? 50 : 75;
                        var match = identity.Bands.SingleOrDefault(item => Line(item.Line) == line &&
                            item.Credit == isCredit && item.Minimum == band);
                        if (band == 0)
                        {
                            rate = 0;
                            rule = "Cumplimiento inferior al 50 %";
                        }
                        else if (match is null)
                        {
                            critical = true;
                            reasons.Add("No hay una tasa configurada para el asesor, la línea, la condición de pago y la banda.");
                        }
                        else
                        {
                            rate = Rate(match, days.Value);
                            rule = $"{identity.Name} · {line} · {(isCredit == true ? "Crédito" : "Contado")} · banda {band} % · {days} días";
                        }
                    }
                }
                var explicitlyChecked = decision?.Action is "aceptar" or "confirmar";
                var hasBlock = critical || reasons.Count > 0 && !explicitlyChecked;
                if (!hasBlock && paidOn is not null && rate is not null && !claims.Add(claimKey))
                {
                    hasBlock = true;
                    reasons.Add("El mismo número de factura ya tiene otro pago total en el período. Verifica cuál corresponde.");
                }
                if (reasons.Count > 0)
                    Review(key, "Recaudo", head.Invoice, string.Join(" ", reasons),
                        originals.Select(row => row.Origin).Concat(candidates.Select(row => row.Origin)), hasBlock);
                if (!hasBlock)
                {
                    state = rate is null ? "Pago pendiente" : rate == 0 ? "Sin comisión" : "Liquidada";
                    if (paidOn is not null && rate is not null)
                    {
                        if (identity!.Chief) chiefCommission = Money(collected * rate.Value / 100);
                        else
                        {
                            commission = Money(collected * rate.Value / 100);
                            chiefCommission = chief is null ? 0 : Money(collected * 0.01m);
                        }
                    }
                }
            }
            var taxes = originals.Select(row => row.Tax).OfType<decimal>().Distinct().ToArray();
            var nits = candidates.Select(row => row.Nit).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct().ToArray();
            lines.Add(new(grouped.Key, head.Invoice, head.Customer, nits.Length == 1 ? nits[0] : null, advisor, line,
                head.Invoiced, head.Due, paidOn, head.Term, isCredit, days, sale, taxes.Length == 1 ? taxes[0] : null, collected, required, sale - collected,
                attainment, rate, commission, chiefCommission, state, rule, originals));
        }

        var payout = lines.Where(line => line.State is "Liquidada" or "Sin comisión").ToLookup(line => CommissionText.Key(line.Advisor));
        var totalsByAdvisor = new List<CommissionAdvisorTotal>();
        foreach (var key in salesByAdvisor.Keys.Union(commercialByAdvisor.Keys).Union(payout.Select(group => group.Key))
            .Union(data.Settings.Advisors.Select(advisor => CommissionText.Key(advisor.Name))).Order())
        {
            var rule = advisors.GetValueOrDefault(key);
            var name = rule?.Name ?? mainNames[key].FirstOrDefault()?.Advisor ?? Name(commercialNames[key].FirstOrDefault()?.Advisor ?? "") ?? key;
            var sales = salesByAdvisor.GetValueOrDefault(key);
            totalsByAdvisor.Add(new(name, sales, commercialByAdvisor.TryGetValue(key, out var value) ? value : null,
                rule?.Target, rule is { Target: > 0 } ? sales / rule.Target : null,
                payout[key].Sum(line => line.Collected), payout[key].Sum(line => line.Commission),
                rule is { Chief: true } ? lines.Sum(line => line.ChiefCommission) : 0));
        }
        if (chief is null && lines.Any(line => line.State is "Liquidada" or "Sin comisión"))
            Review("reglas:jefatura", "Configuración", "Jefatura Comercial", "Identifica a la jefa comercial en las metas y matrices del período.", [], true);
        return new(totalsByAdvisor.ToArray(), detail.ToArray(), lines.OrderBy(line => line.Issued).ThenBy(line => line.Invoice).ToArray(),
            reviews.ToArray(), claims.Order().ToArray(), sources);
    }

    public static decimal Rate(CommissionBand band, int lateDays)
    {
        if (lateDays <= 0) return band.OnTime;
        if (lateDays <= (band.Credit ? 30 : 15)) return band.Early;
        return lateDays <= (band.Credit ? 60 : 30) ? band.Late : band.Final;
    }

    private static string Line(string? value)
    {
        var key = CommissionText.Key(value);
        return Rolls.Contains(key) ? "ROLLOS" : key;
    }

    private static bool SameCustomer(string nit, string customer, CommissionInvoiceInfo info)
    {
        if (!string.IsNullOrWhiteSpace(nit) && !string.IsNullOrWhiteSpace(info.Nit))
            return CommissionText.Key(nit) == CommissionText.Key(info.Nit);
        return string.IsNullOrWhiteSpace(customer) || string.IsNullOrWhiteSpace(info.Customer) ||
            CommissionText.Key(customer) == CommissionText.Key(info.Customer);
    }

    private static bool NeedsReview(CommissionReceipt row)
    {
        var description = CommissionText.Key(row.ReceiptDetail);
        return row.Collected < row.Invoiced || row.Amount <= 0 || row.Sale == 0 ||
            new[] { "NOTA CREDITO", "ANTICIPO", "CRUCE", "REVERS", "ANUL" }.Any(description.Contains);
    }

    private static DateOnly? PaidOn(IEnumerable<CommissionReceipt> receipts, decimal required)
    {
        var accumulated = 0m;
        DateOnly? lastCrossing = null;
        foreach (var day in receipts.GroupBy(row => row.Collected).OrderBy(group => group.Key))
        {
            accumulated += day.Sum(row => row.Amount);
            lastCrossing = accumulated < required ? null : lastCrossing ?? day.Key;
        }
        return lastCrossing;
    }

    private static decimal Money(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);
}
