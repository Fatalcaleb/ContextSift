using System.Text;
using System.Text.RegularExpressions;

namespace ContextSift.Core;

public sealed record Excerpt(SourceBlock Block, string Text, int Offset, string? Category, bool IncludesNextBlock)
{
    public string Reference => IncludesNextBlock ? $"{Block.ShortReference} (+ following block)" : Block.ShortReference;

    public string CopyText(SourceDocument source) =>
        $"{Text}\n[{source.Title} · {Block.Reference}{(IncludesNextBlock ? " and following block" : "")}]{(source.Url is null ? "" : "\n" + source.Url)}";
}

public sealed record Brief(SourceDocument Source, string[] Focus, Excerpt[] Excerpts, string[] Messages, int WordLimit)
{
    public int CondensedWords => TextRules.CountWords(Format());

    public string Format(bool markdown = false)
    {
        var output = new StringBuilder(Header(Source, Focus, markdown));
        foreach (var section in Excerpts.GroupBy(excerpt => excerpt.Block.Section))
        {
            output.Append('\n').Append(markdown ? "## " : "").AppendLine(Escape(section.First().Block.Heading, markdown));
            foreach (var excerpt in section)
                output.AppendLine(Line(excerpt, markdown));
        }
        return output.ToString().ReplaceLineEndings("\n").TrimEnd() + "\n";
    }

    internal static string Header(SourceDocument source, string[] focus, bool markdown)
    {
        var result = (markdown ? "# " : "") + Escape(source.Title, markdown) + "\n";
        if (source.Url is not null)
            result += "Source: " + (markdown ? $"<{source.Url}>" : source.Url) + "\n";
        if (focus.Length > 0)
            result += "Focus: " + Escape(string.Join(", ", focus), markdown) + "\n";
        return result;
    }

    internal static string Line(Excerpt excerpt, bool markdown)
    {
        var reference = $"[{excerpt.Reference}]";
        return (markdown ? "- " : "") + (excerpt.Category is null ? "" : excerpt.Category + " · ") +
            Escape(excerpt.Text, markdown) + " " + Escape(reference, markdown);
    }

    private static string Escape(string value, bool markdown) => markdown
        ? Regex.Replace(value, @"[\\\x60*_{}\[\]()<>#!|~]", @"\$0") : value;
}

public static class BriefBuilder
{
    public const int Short = 120;
    public const int Standard = 300;
    public const int Detailed = 650;
    public const int MaximumLimit = 10_000;

    private static readonly Regex FocusSeparator = new(@"[,;\r\n]+", Rx);
    private static readonly Regex Requirement = new(@"\b(?:must|shall|required|prohibited|mandatory)\b", Rx);
    private static readonly Regex Dates = new(
        @"\b(?:\d{4}-\d{2}-\d{2}|\d{1,2}/\d{1,2}/\d{2,4}|(?:Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|Jun(?:e)?|Jul(?:y)?|Aug(?:ust)?|Sep(?:tember)?|Oct(?:ober)?|Nov(?:ember)?|Dec(?:ember)?)\.?\s+\d{1,2}(?:st|nd|rd|th)?|(?:within|at least|no later than)\s+\d+\s+(?:business\s+)?(?:hours?|days?|weeks?|months?))\b", Rx);
    private static readonly Regex Quantity = new(@"\b\d+(?:[.,]\d+)?\s*(?:%|[a-zµ°]{1,12}\b)", Rx);
    private static readonly Regex Boundary = new(@"[.!?]+[""”’')\]]*\s+(?=[""“‘'(\[]*[\p{Lu}\p{N}])", RegexOptions.CultureInvariant);
    private static readonly Regex Abbreviation = new(@"\b(?:[a-z]|mr|mrs|ms|dr|prof|vs|etc|approx|dept|fig|no|inc|ltd|e\.g|i\.e|u\.s)\.$", Rx);
    private static readonly Regex Continuation = new(
        @"^(?:however\b|unless\b|except\b|otherwise\b|provided\b|only\b|but\b|if\b|where\b|when\b|subject to\b|this (?:applies|does not|exception|rule|requirement)\b|(?:an?|the|one) exception\b|in (?:that|this) case\b)", Rx);
    private static readonly Regex ReferBack = new(@"^(?:it|they|these|those|this|that|such)\b", Rx);
    private static readonly Regex Boilerplate = new(@"^(?:all rights reserved\b|copyright\s*(?:©|\(c\)|\d)|page\s+\d+(?:\s+of\s+\d+)?$|table of contents$)", Rx);
    private const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static Brief Generate(SourceDocument source, string? focusInput, int wordLimit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(wordLimit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(wordLimit, MaximumLimit);
        if (focusInput?.Length > 1_000)
            throw new ArgumentException("Focus terms are limited to 1,000 characters.");

        var focus = FocusSeparator.Split(focusInput ?? "").Select((value, index) => CleanFocus(value, index))
            .Where(value => TextRules.CountWords(value) > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var patterns = focus.Select(term => (Phrase: MatchWords(term),
            Keys: TextRules.Words().Matches(term).Select(match => match.Value)
                .Where(word => word.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).Select(MatchWords).ToArray())).ToArray();
        var candidates = new List<Candidate>();
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var focusSeen = new bool[focus.Length];
        var contextualBlocks = new HashSet<int>();

        for (var index = 0; index < source.Blocks.Length; index++)
        {
            var block = source.Blocks[index];
            if (contextualBlocks.Contains(block.Id) || Boilerplate.IsMatch(block.Text))
                continue;
            var headingOnly = block.Kind == BlockKind.Heading &&
                (index == source.Blocks.Length - 1 || source.Blocks[index + 1].Kind == BlockKind.Heading);
            if (block.Kind == BlockKind.Heading && (!headingOnly || block.Text == source.Title))
                continue;

            var spans = Split(block).ToArray();
            for (var spanIndex = 0; spanIndex < spans.Length; spanIndex++)
            {
                var (offset, length) = spans[spanIndex];
                var value = block.Text.Substring(offset, length);
                var next = index + 1 < source.Blocks.Length ? source.Blocks[index + 1] : null;
                var includeNext = spanIndex == spans.Length - 1 && next is { Kind: BlockKind.Paragraph } &&
                    next.Section == block.Section && next.Page == block.Page && Continuation.IsMatch(next.Text);
                if (includeNext)
                {
                    value += " " + next!.Text;
                    contextualBlocks.Add(next.Id);
                }

                var normalized = string.Join(" ", TextRules.Words().Matches(value).Select(match => match.Value))
                    .ToUpperInvariant();
                if (normalized.Length == 0 || !unique.Add(normalized))
                    continue;

                var count = TextRules.CountWords(value);
                var requirement = Requirement.IsMatch(value);
                var date = Dates.IsMatch(value);
                var rank = (requirement ? 6 : 0) + (date ? 5 : 0) + (Quantity.IsMatch(value) ? 2 : 0)
                    + (offset == 0 ? 2 : 0) + (block.Id <= 4 ? 2 : 0);
                var matching = false;
                for (var termIndex = 0; termIndex < patterns.Length; termIndex++)
                {
                    var pattern = patterns[termIndex];
                    var exact = pattern.Phrase.IsMatch(value);
                    var heading = pattern.Phrase.IsMatch(block.Heading);
                    var frequency = pattern.Keys.Sum(key => Math.Min(4, key.Count(value)));
                    if (!exact && !heading && frequency == 0)
                        continue;
                    matching = true;
                    focusSeen[termIndex] = true;
                    rank += (exact ? 60 : 0) + (heading ? 22 : 0) + frequency * 3;
                }

                var category = requirement && date ? "Requirements / Dates" : requirement ? "Requirements" : date ? "Dates" : null;
                candidates.Add(new(new(block, value, offset, category, includeNext), rank, matching));
            }
        }

        var ordered = candidates.OrderByDescending(candidate => candidate.Rank)
            .ThenBy(candidate => candidate.Excerpt.Block.Id).ThenBy(candidate => candidate.Excerpt.Offset).ToArray();
        var remaining = wordLimit - TextRules.CountWords(Brief.Header(source, focus, false));
        var selected = new HashSet<Candidate>();
        var covered = new HashSet<int>();

        void Select(IEnumerable<Candidate> sequence, bool firstPerSection)
        {
            foreach (var candidate in sequence)
            {
                var excerpt = candidate.Excerpt;
                var section = excerpt.Block.Section;
                var isNew = !covered.Contains(section);
                if (selected.Contains(candidate) || (firstPerSection && !isNew))
                    continue;
                var cost = TextRules.CountWords(Brief.Line(excerpt, false)) +
                    (isNew ? TextRules.CountWords(excerpt.Block.Heading) : 0);
                if (cost > remaining)
                    continue;
                remaining -= cost;
                selected.Add(candidate);
                covered.Add(section);
            }
        }

        if (focus.Length == 0 || !focusSeen.Contains(true))
        {
            Select(ordered, firstPerSection: true);
            Select(ordered, firstPerSection: false);
        }
        else
            Select(ordered.Where(candidate => candidate.Matching), firstPerSection: false);

        var messages = new List<string>(source.Warnings);
        var absent = focus.Where((_, index) => !focusSeen[index]).ToArray();
        if (absent.Length > 0)
            messages.Add($"No matches for: {string.Join(", ", absent)}." +
                (absent.Length == focus.Length ? " Showing a general brief when space allows." : ""));
        var omitted = ordered.Count(candidate => candidate.Matching && !selected.Contains(candidate));
        if (omitted > 0)
            messages.Add($"The {wordLimit}-word limit left out {omitted} matching passage{(omitted == 1 ? "" : "s")}.");
        if (selected.Count == 0)
            messages.Add("No complete excerpt fits. Increase the word limit or narrow the focus.");
        if (remaining < 0)
            messages.Add("The title and source details exceed this word limit.");

        return new(source, focus, selected.Select(candidate => candidate.Excerpt)
            .OrderBy(excerpt => excerpt.Block.Id).ThenBy(excerpt => excerpt.Offset).ToArray(),
            messages.ToArray(), wordLimit);
    }

    private static string CleanFocus(string value, int index)
    {
        value = value.Trim();
        if (index > 0 && value.StartsWith("and ", StringComparison.OrdinalIgnoreCase))
            value = value[4..].TrimStart();
        return value.Trim('"', '“', '”');
    }

    private static Regex MatchWords(string phrase)
    {
        var parts = TextRules.Words().Matches(phrase).Select(match => Regex.Escape(match.Value));
        return new Regex(@"(?<![\p{L}\p{N}])" + string.Join(@"\s+", parts) + @"(?![\p{L}\p{N}])", Rx);
    }

    private static IEnumerable<(int Offset, int Length)> Split(SourceBlock block)
    {
        var text = block.Text;
        if (block.Kind != BlockKind.Paragraph || TextRules.CountWords(text) <= 35)
        {
            yield return (0, text.Length);
            yield break;
        }

        var start = 0;
        foreach (Match match in Boundary.Matches(text))
        {
            var after = match.Index + match.Length;
            var before = match.Index;
            var snippet = text[Math.Max(start, before - 16)..Math.Min(text.Length, before + 1)];
            if (Abbreviation.IsMatch(snippet) || StartsWithContext(text, after))
                continue;
            yield return (start, after - start - 1);
            start = after;
        }
        if (start < text.Length)
            yield return (start, text.Length - start);
    }

    private static bool StartsWithContext(string text, int offset)
    {
        var start = text.AsSpan(offset, Math.Min(80, text.Length - offset));
        return Continuation.IsMatch(start) || ReferBack.IsMatch(start);
    }

    private sealed record Candidate(Excerpt Excerpt, int Rank, bool Matching);
}
