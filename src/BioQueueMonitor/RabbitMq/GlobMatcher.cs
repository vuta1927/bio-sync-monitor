namespace BioQueueMonitor.RabbitMq;

internal static class GlobMatcher
{
    public static bool IsMatch(string value, string pattern)
    {
        var memo = new Dictionary<(int Value, int Pattern), bool>();
        return Match(value, pattern, 0, 0, memo);
    }

    public static bool IsMatchAny(string value, IEnumerable<string> patterns) =>
        patterns.Any(pattern => IsMatch(value, pattern));

    private static bool Match(
        string value,
        string pattern,
        int valueIndex,
        int patternIndex,
        Dictionary<(int Value, int Pattern), bool> memo)
    {
        if (memo.TryGetValue((valueIndex, patternIndex), out var cached)) return cached;
        bool matched;
        if (patternIndex == pattern.Length)
        {
            matched = valueIndex == value.Length;
        }
        else if (pattern[patternIndex] == '*')
        {
            while (patternIndex + 1 < pattern.Length && pattern[patternIndex + 1] == '*') patternIndex++;
            matched = Match(value, pattern, valueIndex, patternIndex + 1, memo) ||
                valueIndex < value.Length && Match(value, pattern, valueIndex + 1, patternIndex, memo);
        }
        else if (valueIndex == value.Length)
        {
            matched = false;
        }
        else if (pattern[patternIndex] == '?')
        {
            matched = Match(value, pattern, valueIndex + 1, patternIndex + 1, memo);
        }
        else if (pattern[patternIndex] == '[' &&
                 TryCharacterClass(pattern, patternIndex, value[valueIndex], out var classEnd, out var classMatch))
        {
            matched = classMatch && Match(value, pattern, valueIndex + 1, classEnd + 1, memo);
        }
        else
        {
            matched = value[valueIndex] == pattern[patternIndex] &&
                Match(value, pattern, valueIndex + 1, patternIndex + 1, memo);
        }
        memo[(valueIndex, patternIndex)] = matched;
        return matched;
    }

    private static bool TryCharacterClass(
        string pattern,
        int openingIndex,
        char value,
        out int closingIndex,
        out bool matched)
    {
        var cursor = openingIndex + 1;
        var negated = cursor < pattern.Length && pattern[cursor] == '!';
        if (negated) cursor++;
        var start = cursor;
        if (cursor < pattern.Length && pattern[cursor] == ']') cursor++;
        while (cursor < pattern.Length && pattern[cursor] != ']') cursor++;
        closingIndex = cursor;
        if (cursor >= pattern.Length)
        {
            matched = false;
            return false;
        }

        matched = MatchesClassContent(pattern.AsSpan(start, cursor - start), value);
        if (negated) matched = !matched;
        return true;
    }

    private static bool MatchesClassContent(ReadOnlySpan<char> content, char value)
    {
        for (var index = 0; index < content.Length; index++)
        {
            if (index + 2 < content.Length && content[index + 1] == '-')
            {
                var first = content[index];
                var last = content[index + 2];
                index += 2;
                if (first <= last && value >= first && value <= last) return true;
            }
            else if (value == content[index])
            {
                return true;
            }
        }
        return false;
    }
}
