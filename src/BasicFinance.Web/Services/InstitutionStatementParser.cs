using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BasicFinance.Web.Services;

/// <summary>Supported source layouts. Each profile is deliberately distinct.</summary>
public enum StatementSourceProfile
{
    Unknown,
    UbsBrokerage,
    LifeSightRetirement,
    AtomicBanking,
    RobinhoodBrokerage,
    RobinhoodBank,
    ChaseBanking,
    OfxBanking,
    QifBanking,
    GenericCsv
}

/// <summary>
/// A lossless source row plus commonly used normalized values. SourceFields retains
/// the original header/value pairs so later mapping changes do not destroy source data.
/// </summary>
public sealed class ParsedStatementRow
{
    public int RowNumber { get; init; }
    public Dictionary<string, string> SourceFields { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTime? TransactionDate { get; set; }
    public DateTime? PostingDate { get; set; }
    public DateTime? EffectiveDate { get; set; }
    public DateTime? ActivityDate { get; set; }
    public DateTime? ProcessDate { get; set; }
    public DateTime? SettlementDate { get; set; }
    public string? Description { get; set; }
    public string? SourceType { get; set; }
    public string? SourceSubType { get; set; }
    public string? ExtendedDescription { get; set; }
    public string? SourceStatus { get; set; }
    public string? SourceCategory { get; set; }
    public string? SourceReference { get; set; }
    public string? ExternalAccountNumberLast4 { get; set; }
    public string? FriendlyAccountName { get; set; }
    public string? Instrument { get; set; }
    public string? Symbol { get; set; }
    public string? Cusip { get; set; }
    public string? FundName { get; set; }
    public string? Source { get; set; }
    public string? Memo { get; set; }
    public string? CheckNumber { get; set; }
    public string? ReferenceNumber { get; set; }
    public string? TransactionCode { get; set; }
    public string? PostingStatus { get; set; }
    public decimal? SignedAmount { get; set; }
    public decimal? RunningBalance { get; set; }
    public decimal? Quantity { get; set; }
    public decimal? Price { get; set; }
    public decimal? UnitCount { get; set; }
    public decimal? UnitValue { get; set; }
    public string? ValidationError { get; set; }
    public bool RequiresReview { get; set; }
    public bool CanPost => ValidationError is null && !RequiresReview;
    public string? DuplicateFingerprint { get; set; }
}

public sealed class InstitutionStatementParser
{
    private static readonly string[] UbsHeaders =
        ["accountnumber", "date", "activity", "description", "symbol", "cusip", "type", "quantity", "price", "amount", "friendlyaccountname"];
    private static readonly string[] LifeSightHeaders =
        ["transactiontype", "date", "source", "fundname", "unitcount", "unitvalue", "transactionamount"];
    private static readonly string[] AtomicHeaders =
        ["transactionid", "postingdate", "effectivedate", "transactiontype", "postingstatus", "amount", "checknumber", "referencenumber", "description", "transactioncategory", "type", "balance", "memo", "extendeddescription"];
    private static readonly string[] RobinhoodBrokerageHeaders =
        ["activitydate", "processdate", "settledate", "instrument", "description", "transcode", "quantity", "price", "amount"];
    private static readonly string[] RobinhoodBankHeaders = ["date", "description", "amount"];
    private static readonly string[] ChaseHeaders =
        ["transactiondate", "postdate", "description", "category", "type", "amount", "memo"];

    public StatementSourceProfile DetectProfile(string csv)
    {
        var records = ReadCsv(csv);
        if (records.Count == 0) return StatementSourceProfile.Unknown;
        var headers = records[0].Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Prefer the most specific header sets before generic layouts.
        if (ContainsAll(headers, UbsHeaders)) return StatementSourceProfile.UbsBrokerage;
        if (ContainsAll(headers, LifeSightHeaders)) return StatementSourceProfile.LifeSightRetirement;
        if (ContainsAll(headers, AtomicHeaders)) return StatementSourceProfile.AtomicBanking;
        if (ContainsAll(headers, RobinhoodBrokerageHeaders)) return StatementSourceProfile.RobinhoodBrokerage;
        if (ContainsAll(headers, ChaseHeaders)) return StatementSourceProfile.ChaseBanking;
        // Generic CSV accepts common bank exports with a signed Amount or Debit/Credit columns.
        // Robinhood Bank remains an explicit selection because its layout is not unique.
        if (HasGenericCsvColumns(headers) && (headers.Any(h => h is "debit" or "withdrawal" or "moneyout" or "outflow") || headers.Any(h => h is "credit" or "deposit" or "moneyin" or "inflow") || headers.Any(h => h is "transactiondate" or "merchant" or "posteddate" or "postingdate" or "transdate"))) return StatementSourceProfile.GenericCsv;
        return StatementSourceProfile.Unknown;
    }

    public IReadOnlyList<ParsedStatementRow> Parse(string csv, StatementSourceProfile profile, string accountKey)
    {
        if (profile == StatementSourceProfile.Unknown)
            throw new InvalidDataException("The statement format was not recognized. Select a supported institution profile.");
        if (string.IsNullOrWhiteSpace(accountKey))
            throw new ArgumentException("A selected internal account key is required.", nameof(accountKey));
        var records = ReadCsv(csv);
        if (records.Count < 2) throw new InvalidDataException("The CSV must contain a header and at least one data row.");

        var headers = records[0].Select(h => h.Trim()).ToArray();
        var normalized = headers.Select(Normalize).ToArray();
        ValidateProfileHeaders(profile, normalized);
        var rows = new List<ParsedStatementRow>();

        for (var i = 1; i < records.Count; i++)
        {
            var values = records[i];
            if (values.All(string.IsNullOrWhiteSpace)) continue;
            var row = new ParsedStatementRow { RowNumber = i + 1 };
            if (values.Count > headers.Length)
            {
                row.ValidationError = $"This row has {values.Count} values but the header has {headers.Length} columns.";
                rows.Add(row);
                continue;
            }
            for (var h = 0; h < headers.Length; h++)
            {
                var sourceValue = h < values.Count ? values[h] : string.Empty;
                // Never retain a full brokerage account number in the source payload.
                if (profile == StatementSourceProfile.UbsBrokerage && Normalize(headers[h]) == "accountnumber")
                {
                    var digits = new string(sourceValue.Where(char.IsDigit).ToArray());
                    sourceValue = digits.Length >= 4 ? $"****{digits[^4..]}" : string.Empty;
                }
                row.SourceFields[headers[h]] = sourceValue;
            }

            string Get(string key) {
                var index = Array.IndexOf(normalized, Normalize(key));
                return index >= 0 && index < values.Count ? values[index].Trim() : string.Empty;
            }
            DateTime? Date(string key) => TryDate(Get(key));
            decimal? Number(string key) => TryDecimal(Get(key));

            try
            {
                switch (profile)
                {
                    case StatementSourceProfile.UbsBrokerage:
                        row.TransactionDate = Date("Date");
                        var accountDigits = new string(Get("Account Number").Where(char.IsDigit).ToArray());
                        row.ExternalAccountNumberLast4 = accountDigits.Length >= 4 ? accountDigits[^4..] : null;
                        row.FriendlyAccountName = Get("Friendly Account Name");
                        row.Description = FirstNonEmpty(Get("Description"), Get("Activity"));
                        row.SourceSubType = Get("Type");
                        row.SourceType = Get("Type");
                        row.SourceCategory = Get("Activity");
                        row.Symbol = Get("Symbol");
                        row.Cusip = Get("Cusip");
                        row.Quantity = Number("Quantity");
                        row.Price = Number("Price");
                        row.SignedAmount = Number("Amount");
                        break;
                    case StatementSourceProfile.LifeSightRetirement:
                        row.TransactionDate = Date("Date");
                        row.Description = Get("Fund Name");
                        row.SourceType = Get("Transaction Type");
                        row.Source = Get("Source");
                        row.FundName = Get("Fund Name");
                        row.UnitCount = Number("Unit Count");
                        row.UnitValue = Number("Unit Value");
                        row.SignedAmount = Number("Transaction Amount");
                        break;
                    case StatementSourceProfile.AtomicBanking:
                        row.SourceReference = Get("Transaction ID");
                        row.TransactionDate = Date("Posting Date");
                        row.PostingDate = Date("Posting Date");
                        row.EffectiveDate = Date("Effective Date");
                        row.SourceType = Get("Transaction Type");
                        row.SourceSubType = Get("Type");
                        row.SourceStatus = Get("Posting Status");
                        row.PostingStatus = Get("Posting Status");
                        row.SignedAmount = Number("Amount");
                        row.CheckNumber = Get("Check Number");
                        row.ReferenceNumber = Get("Reference Number");
                        row.Description = Get("Description");
                        row.SourceCategory = Get("Transaction Category");
                        row.Memo = Get("Memo");
                        row.ExtendedDescription = Get("Extended Description");
                        row.RunningBalance = Number("Balance");
                        break;
                    case StatementSourceProfile.RobinhoodBrokerage:
                        row.ActivityDate = Date("Activity Date");
                        row.ProcessDate = Date("Process Date");
                        row.SettlementDate = Date("Settle Date");
                        row.TransactionDate = row.ActivityDate;
                        row.Instrument = Get("Instrument");
                        row.Description = Get("Description");
                        row.TransactionCode = Get("Trans Code");
                        row.SourceType = row.TransactionCode;
                        row.Quantity = Number("Quantity");
                        row.Price = Number("Price");
                        row.SignedAmount = Number("Amount");
                        break;
                    case StatementSourceProfile.RobinhoodBank:
                        row.TransactionDate = Date("Date");
                        row.Description = Get("Description");
                        row.SignedAmount = Number("Amount");
                        break;
                    case StatementSourceProfile.GenericCsv:
                        row.TransactionDate = Date(FindHeader(headers, normalized, "transactiondate", "date", "posteddate", "postingdate", "transdate"));
                        row.PostingDate = Date(FindHeader(headers, normalized, "postdate", "posteddate", "postingdate"));
                        row.Description = Get(FindHeader(headers, normalized, "description", "payee", "merchant", "name", "details", "transaction"));
                        var amountColumn = FindHeader(headers, normalized, "amount", "transactionamount", "value");
                        var debitColumn = FindHeader(headers, normalized, "debit", "withdrawal", "moneyout", "outflow");
                        var creditColumn = FindHeader(headers, normalized, "credit", "deposit", "moneyin", "inflow");
                        if (amountColumn.Length > 0)
                        {
                            row.SignedAmount = Number(amountColumn);
                        }
                        else
                        {
                            var debitText = Get(debitColumn);
                            var creditText = Get(creditColumn);
                            var debit = Number(debitColumn);
                            var credit = Number(creditColumn);
                            if (!string.IsNullOrWhiteSpace(debitText) && !string.IsNullOrWhiteSpace(creditText))
                                throw new FormatException("Only one of Debit or Credit may contain an amount on a row.");
                            if (debit is < 0 || credit is < 0)
                                throw new FormatException("Debit and Credit columns must contain non-negative amounts.");
                            row.SignedAmount = !string.IsNullOrWhiteSpace(debitText) ? -debit : credit;
                        }
                        row.SourceCategory = Get(FindHeader(headers, normalized, "category", "transactioncategory"));
                        row.SourceType = Get(FindHeader(headers, normalized, "type", "transactiontype"));
                        row.SourceReference = Get(FindHeader(headers, normalized, "transactionid", "reference", "ref", "fitid"));
                        row.Memo = Get(FindHeader(headers, normalized, "memo", "notes", "note"));
                        row.RunningBalance = Number(FindHeader(headers, normalized, "balance", "runningbalance"));
                        break;
                    case StatementSourceProfile.ChaseBanking:
                        row.TransactionDate = Date("Transaction Date");
                        row.PostingDate = Date("Post Date");
                        row.Description = Get("Description");
                        row.SourceCategory = Get("Category");
                        row.SourceType = Get("Type");
                        row.SignedAmount = Number("Amount");
                        row.Memo = Get("Memo");
                        break;
                }

                if (row.TransactionDate is null)
                    throw new FormatException("A valid transaction or posting date is required.");
                if (row.SignedAmount is null)
                    throw new FormatException("A valid signed amount is required.");
                if (string.IsNullOrWhiteSpace(row.Description))
                    throw new FormatException("A transaction description is required.");

                if (profile == StatementSourceProfile.AtomicBanking &&
                    IsNonPostableAtomicStatus(row.PostingStatus))
                    row.RequiresReview = true;

                // No Robinhood transaction-code mapping is configured yet. Keep these rows
                // staged until a reviewed mapping is supplied rather than guessing semantics.
                if (profile == StatementSourceProfile.RobinhoodBrokerage)
                    row.RequiresReview = true;

                row.DuplicateFingerprint = BuildFingerprint(profile, accountKey, row);
            }
            catch (FormatException ex)
            {
                row.ValidationError = ex.Message;
            }

            rows.Add(row);
        }

        if (rows.Count == 0) throw new InvalidDataException("No transaction rows were found.");
        return rows;
    }

    public IReadOnlyList<ParsedStatementRow> ParseOfx(string content, string accountKey)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidDataException("The OFX/QFX statement is empty.");
        if (string.IsNullOrWhiteSpace(accountKey))
            throw new ArgumentException("A selected internal account key is required.", nameof(accountKey));

        // OFX 1.x/QFX commonly uses SGML records without closing </STMTTRN>
        // tags, while OFX 2.x uses XML-style closing tags. Stop each record at
        // either its closing tag, the next transaction, or the end of the bank list.
        var matches = System.Text.RegularExpressions.Regex.Matches(
            content,
            @"<STMTTRN>(.*?)(?:(?:</STMTTRN>)|(?=<STMTTRN>)|(?=</BANKTRANLIST>)|(?=</STMTRS>)|(?=</OFX>)|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        if (matches.Count == 0)
            throw new InvalidDataException("No bank transactions were found. The file must contain OFX STMTTRN records.");

        static string ReadTag(string block, string tag)
        {
            var match = System.Text.RegularExpressions.Regex.Match(
                block, $@"<{tag}>([^<\r\n]*)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return match.Success ? System.Net.WebUtility.HtmlDecode(match.Groups[1].Value.Trim()) : string.Empty;
        }

        static DateTime? ReadOfxDate(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var digits = new string(value.TakeWhile(char.IsDigit).ToArray());
            if (digits.Length < 8 || !DateTime.TryParseExact(digits[..8], "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
            return date.Date;
        }

        var rows = new List<ParsedStatementRow>();
        for (var index = 0; index < matches.Count; index++)
        {
            var block = matches[index].Groups[1].Value;
            var amountText = ReadTag(block, "TRNAMT");
            var row = new ParsedStatementRow { RowNumber = index + 1 };
            row.TransactionDate = ReadOfxDate(ReadTag(block, "DTPOSTED"));
            row.PostingDate = row.TransactionDate;
            row.Description = FirstNonEmpty(ReadTag(block, "NAME"), ReadTag(block, "MEMO"), ReadTag(block, "PAYEE"));
            row.SourceReference = ReadTag(block, "FITID");
            row.SourceType = ReadTag(block, "TRNTYPE");
            row.Memo = ReadTag(block, "MEMO");
            row.SignedAmount = TryDecimal(amountText);
            row.SourceFields["TRNTYPE"] = row.SourceType ?? string.Empty;
            row.SourceFields["DTPOSTED"] = ReadTag(block, "DTPOSTED");
            row.SourceFields["TRNAMT"] = amountText;
            row.SourceFields["FITID"] = row.SourceReference ?? string.Empty;
            row.SourceFields["NAME"] = ReadTag(block, "NAME");
            row.SourceFields["MEMO"] = row.Memo ?? string.Empty;

            if (row.TransactionDate is null) row.ValidationError = "A valid OFX posting date is required.";
            else if (row.SignedAmount is null) row.ValidationError = "A valid OFX transaction amount is required.";
            else if (string.IsNullOrWhiteSpace(row.Description)) row.ValidationError = "A transaction name or memo is required.";
            else
            {
                row.DuplicateFingerprint = BuildFingerprint(StatementSourceProfile.OfxBanking, accountKey, row);
            }
            rows.Add(row);
        }
        return rows;
    }

    public IReadOnlyList<ParsedStatementRow> ParseQif(string content, string accountKey)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidDataException("The QIF statement is empty.");
        if (string.IsNullOrWhiteSpace(accountKey))
            throw new ArgumentException("A selected internal account key is required.", nameof(accountKey));

        var rows = new List<ParsedStatementRow>();
        var fields = new Dictionary<char, string>();
        var rowNumber = 0;

        void FinishRecord()
        {
            if (fields.Count == 0) return;
            rowNumber++;
            var dateText = fields.GetValueOrDefault('D') ?? string.Empty;
            var amountText = fields.GetValueOrDefault('T') ?? string.Empty;
            DateTime? date = null;
            string[] formats = ["M/d/yyyy", "M/d/yy", "MM/dd/yyyy", "MM/dd/yy",
                "d/M/yyyy", "d-MMM-yyyy", "yyyy-MM-dd", "MMM d yyyy"];
            if (DateTime.TryParseExact(dateText.Trim().Replace("'", "/"), formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces, out var parsedDate))
                date = parsedDate.Date;
            else if (DateTime.TryParse(dateText, CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces, out parsedDate))
                date = parsedDate.Date;

            var amount = TryDecimal(amountText);
            var row = new ParsedStatementRow
            {
                RowNumber = rowNumber,
                TransactionDate = date,
                PostingDate = date,
                Description = FirstNonEmpty(fields.GetValueOrDefault('P') ?? string.Empty,
                    fields.GetValueOrDefault('M') ?? string.Empty),
                Memo = fields.GetValueOrDefault('M'),
                CheckNumber = fields.GetValueOrDefault('N'),
                SourceCategory = fields.GetValueOrDefault('L'),
                SourceType = fields.GetValueOrDefault('C'),
                SignedAmount = amount
            };
            foreach (var field in fields)
                row.SourceFields[field.Key.ToString()] = field.Value;

            if (row.TransactionDate is null)
                row.ValidationError = "A valid QIF transaction date is required.";
            else if (row.SignedAmount is null)
                row.ValidationError = "A valid QIF transaction amount is required.";
            else if (string.IsNullOrWhiteSpace(row.Description))
                row.ValidationError = "A QIF payee or memo is required.";
            else
                row.DuplicateFingerprint = BuildFingerprint(StatementSourceProfile.QifBanking, accountKey, row);

            rows.Add(row);
            fields = new Dictionary<char, string>();
        }

        foreach (var rawLine in content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("!", StringComparison.Ordinal)) continue;
            if (line == "^") { FinishRecord(); continue; }
            if (line.Length < 2) continue;
            var code = line[0];
            if (!char.IsLetter(code)) continue;
            fields[char.ToUpperInvariant(code)] = line[1..].Trim();
        }
        FinishRecord();

        if (rows.Count == 0)
            throw new InvalidDataException("No QIF transaction records were found.");
        return rows;
    }

    public static string BuildFingerprint(StatementSourceProfile profile, string accountKey, ParsedStatementRow row)
    {
        // A provider transaction ID is the strongest identity when present. Keep it
        // independent of mutable descriptions/status/amount fields for idempotency.
        if (!string.IsNullOrWhiteSpace(row.SourceReference))
        {
            var sourceIdentity = string.Join("|", profile.ToString(), accountKey.Trim(), row.SourceReference.Trim());
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sourceIdentity)));
        }

        // Stable, culture-invariant fingerprint. Account scope prevents cross-account collisions.
        var parts = new[]
        {
            profile.ToString(), accountKey.Trim(),
            row.TransactionDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            row.PostingDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            row.ActivityDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            row.ProcessDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            row.SettlementDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            row.Instrument, row.Symbol, row.TransactionCode, row.SourceType,
            row.Quantity?.ToString(CultureInfo.InvariantCulture),
            row.Price?.ToString(CultureInfo.InvariantCulture),
            row.SignedAmount?.ToString(CultureInfo.InvariantCulture),
            row.Description, row.SourceCategory, row.Memo
        };
        var canonical = string.Join("|", parts.Select(p => (p ?? string.Empty).Trim()));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static void ValidateProfileHeaders(StatementSourceProfile profile, string[] headers)
    {
        var required = profile switch
        {
            StatementSourceProfile.UbsBrokerage => UbsHeaders,
            StatementSourceProfile.LifeSightRetirement => LifeSightHeaders,
            StatementSourceProfile.AtomicBanking => AtomicHeaders,
            StatementSourceProfile.RobinhoodBrokerage => RobinhoodBrokerageHeaders,
            StatementSourceProfile.RobinhoodBank => RobinhoodBankHeaders,
            StatementSourceProfile.ChaseBanking => ChaseHeaders,
            StatementSourceProfile.GenericCsv => [],
            _ => []
        };
        var set = headers.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (profile == StatementSourceProfile.GenericCsv && !HasGenericCsvColumns(set))
            throw new InvalidDataException("Generic CSV requires Date, Description, and either Amount or Debit/Credit columns.");
        var missing = required.Where(h => !set.Contains(h)).ToArray();
        if (missing.Length > 0)
            throw new InvalidDataException($"The selected {profile} profile is missing required columns: {string.Join(", ", missing)}.");
    }

    private static bool IsNonPostableAtomicStatus(string? status)
    {
        var normalized = Normalize(status ?? string.Empty);
        return normalized is "pending" or "void" or "rejected" or "reversed";
    }

    private static bool ContainsAll(HashSet<string> headers, string[] required) => required.All(headers.Contains);
    private static bool HasGenericCsvColumns(HashSet<string> headers) =>
        headers.Any(h => h is "date" or "transactiondate" or "posteddate" or "postingdate" or "transdate")
        && headers.Any(h => h is "description" or "payee" or "merchant" or "name" or "details" or "transaction")
        && (headers.Any(h => h is "amount" or "transactionamount" or "value")
            || (headers.Any(h => h is "debit" or "withdrawal" or "moneyout" or "outflow")
                && headers.Any(h => h is "credit" or "deposit" or "moneyin" or "inflow")));
    private static string FindHeader(string[] headers, string[] normalized, params string[] aliases)
    {
        foreach (var alias in aliases)
        {
            var index = Array.IndexOf(normalized, alias);
            if (index >= 0) return headers[index];
        }
        return string.Empty;
    }
    private static string Normalize(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;

    private static DateTime? TryDate(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed)
            ? parsed.Date : null;
    }

    private static decimal? TryDecimal(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var cleaned = value.Trim().Replace("$", string.Empty).Replace(",", string.Empty);
        if (cleaned.StartsWith("(") && cleaned.EndsWith(")")) cleaned = "-" + cleaned[1..^1];
        return decimal.TryParse(cleaned, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;
    }

    private static List<List<string>> ReadCsv(string input)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (ch == '"')
            {
                if (quoted && i + 1 < input.Length && input[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = !quoted;
            }
            else if (ch == ',' && !quoted) { record.Add(field.ToString().Trim()); field.Clear(); }
            else if ((ch == '\r' || ch == '\n') && !quoted)
            {
                if (ch == '\r' && i + 1 < input.Length && input[i + 1] == '\n') i++;
                record.Add(field.ToString().Trim()); field.Clear();
                if (record.Any(v => v.Length > 0)) records.Add(record);
                record = [];
            }
            else field.Append(ch);
        }
        if (quoted) throw new InvalidDataException("The CSV contains an unterminated quoted field.");
        record.Add(field.ToString().Trim());
        if (record.Any(v => v.Length > 0)) records.Add(record);
        return records;
    }
}
