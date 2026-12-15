using Bogus;

namespace DataGenerator.Documents;

/// <summary>
/// Text templates for generated documents: names, justifications, line descriptions, clauses,
/// supplier invoice numbers, and the ~2% typos used by the fuzzy-search demo.
/// All text is original (no real company data).
/// </summary>
public static class DocText
{
    public const float TypoChance = 0.02f;

    private static readonly string[] Purposes =
    [
        "new joiners", "office refresh", "quarterly replenishment", "plant maintenance", "project rollout",
        "annual audit", "training programme", "client visit", "safety compliance", "capacity expansion",
        "warehouse restock", "site upgrade", "shutdown maintenance", "product launch", "team offsite",
    ];

    private static readonly string[] ServiceTemplates =
    [
        "{0} installation services", "Annual maintenance contract for {0}", "Consulting hours for {0} review",
        "{0} repair and support", "Onsite technician for {0}", "{0} training sessions", "{0} calibration service",
    ];

    public static readonly string[] UtilityLines =
    [
        "Electricity charges", "Water charges", "Internet and phone services", "Facility cleaning",
        "Security services", "Courier services", "Office rent", "Waste management", "Canteen services",
    ];

    public static readonly string[] RejectionReasons =
    [
        "Damaged in transit", "Wrong specification", "Packaging damaged", "Failed quality check", "Short delivery note",
    ];

    public static readonly string[] PaymentTerms = ["Net 30", "Net 45", "Net 60", "Net 90"];

    public static readonly (string Code, string Title, string Text)[] Clauses =
    [
        ("PAY-01", "Payment terms", "The buyer pays each correct invoice within the agreed payment period. Disputed amounts may be withheld until the dispute is settled."),
        ("LIAB-02", "Limitation of liability", "Neither party is liable for indirect or consequential loss. Total liability under this agreement is capped at the fees paid in the previous twelve months."),
        ("CONF-03", "Confidentiality", "Each party keeps the other party's confidential information secret and uses it only to perform this agreement."),
        ("TERM-04", "Termination", "Either party may end this agreement by written notice if the other party materially breaches it and does not fix the breach within thirty days."),
        ("WARR-05", "Warranty", "The supplier warrants that goods are free from defects in material and workmanship for twelve months from delivery."),
        ("DELV-06", "Delivery", "Goods are delivered to the address on the purchase order. Risk passes to the buyer when the goods are accepted."),
        ("PRICE-07", "Price adjustment", "Prices are fixed for the first year. Later changes need sixty days' written notice and the buyer's approval."),
        ("IP-08", "Intellectual property", "Each party keeps ownership of its existing intellectual property. Work created specifically for the buyer belongs to the buyer."),
        ("INS-09", "Insurance", "The supplier keeps adequate public liability and product liability insurance for the whole term of the agreement."),
        ("FORCE-10", "Force majeure", "Neither party is responsible for delays caused by events beyond its reasonable control, such as natural disasters or strikes."),
        ("GOV-11", "Governing law", "This agreement is governed by the laws of the buyer's country of registration."),
        ("AUD-12", "Audit rights", "The buyer may audit the supplier's records related to this agreement once a year with reasonable notice."),
    ];

    // Common real-world misspellings first (realistic), random letter swap otherwise.
    private static readonly (string From, string To)[] KnownTypos =
    [
        ("laptop", "labtop"), ("Laptop", "Labtop"), ("maintenance", "maintainance"), ("equipment", "equipmnet"),
        ("receive", "recieve"), ("stationery", "stationary"), ("calendar", "calender"),
        ("accommodation", "accomodation"), ("installation", "instalation"), ("quarterly", "quaterly"),
    ];

    public static string DocumentName(Randomizer r, string family, string city) =>
        $"{family} for {r.ArrayElement(Purposes)}, {city}";

    public static string Justification(Randomizer r, string family, string team, string city)
    {
        var purpose = r.ArrayElement(Purposes);
        return $"{char.ToUpperInvariant(purpose[0])}{purpose[1..]}: {family.ToLowerInvariant()} needed by {team}, {city}";
    }

    public static string ServiceLine(Randomizer r, string family) =>
        string.Format(r.ArrayElement(ServiceTemplates), family);

    /// <summary>With ~2% chance, puts one typo into the text (e.g. "labtop").</summary>
    public static string MaybeTypo(Randomizer r, string text)
    {
        if (!r.Bool(TypoChance)) return text;

        foreach (var (from, to) in KnownTypos)
            if (text.Contains(from, StringComparison.Ordinal))
                return text.Replace(from, to, StringComparison.Ordinal);

        // No known word: swap two neighbouring letters in a word of 5+ letters.
        var words = text.Split(' ');
        var candidates = Enumerable.Range(0, words.Length)
                                   .Where(i => words[i].Length >= 5 && words[i].All(char.IsLetter))
                                   .ToArray();
        if (candidates.Length == 0) return text;

        int w = candidates[r.Number(0, candidates.Length - 1)];
        var chars = words[w].ToCharArray();
        int p = r.Number(1, chars.Length - 3);
        (chars[p], chars[p + 1]) = (chars[p + 1], chars[p]);
        words[w] = new string(chars);
        return string.Join(' ', words);
    }

    /// <summary>
    /// Each supplier always uses ONE format (picked by its ID) and counts up within it, so numbers
    /// are unique per supplier (UQ_Invoice_SupplierInvoiceNumber). e.g. INV/24-25/0012, 2026-KD-77, KD778213.
    /// </summary>
    public static string SupplierInvoiceNumber(int supplierId, int sequence, DateTime invoiceDate)
    {
        var letters = $"{(char)('A' + supplierId % 26)}{(char)('A' + supplierId / 26 % 26)}";
        int fiscalYear = invoiceDate.Month >= 4 ? invoiceDate.Year : invoiceDate.Year - 1;   // Apr-Mar
        return (supplierId % 4) switch
        {
            0 => $"INV/{fiscalYear % 100:D2}-{(fiscalYear + 1) % 100:D2}/{sequence:D4}",
            1 => $"{invoiceDate.Year}-{letters}-{sequence}",
            2 => $"{letters}{sequence:D6}",
            _ => $"SI-{sequence:D5}",
        };
    }

    public static int PaymentDays(string terms) => int.Parse(terms["Net ".Length..]);
}
