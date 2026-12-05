namespace Odyssey.Dtos.Books;

/// <summary>
/// ISBN normalisation and checksum (issue #527 §8.3), shared by the server and the WASM client so both validate one
/// way. Spaces and hyphens are removed and a trailing <c>x</c> is upper-cased; what remains must be a valid ISBN-10
/// (mod-11) or a <c>978</c>/<c>979</c> ISBN-13 (mod-10). The normalised form is stored and returned unconverted.
/// </summary>
public static class IsbnRules
{
    /// <summary>
    /// The normalised value, <c>null</c> for an empty or whitespace input, or <c>false</c> when the input is not a valid
    /// ISBN. Never throws.
    /// </summary>
    public static bool TryNormalize(string? input, out string? normalized) =>
        Check(input, out normalized) == IsbnProblem.None;

    /// <summary>
    /// Like <see cref="TryNormalize"/>, but says what is wrong: the length (or a character that is not a digit), the
    /// ISBN-13 prefix, or the check digit of an ISBN-10 or ISBN-13. <see cref="Message"/> turns it into the sentence
    /// both the server's <c>422</c> and the client's field error show. Never throws.
    /// </summary>
    public static IsbnProblem Check(string? input, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            return IsbnProblem.None;
        }

        var chars = new List<char>(input.Length);
        foreach (var c in input)
        {
            if (c is ' ' or '-' or '‐' or '‑' or '‒' or '–' or ' ')
            {
                continue;
            }

            chars.Add(c);
        }

        if (chars.Count > 0 && chars[^1] == 'x')
        {
            chars[^1] = 'X';
        }

        var candidate = new string(chars.ToArray());
        if (candidate.Length == 10 && IsIsbn10Shape(candidate))
        {
            if (Isbn10CheckDigit(candidate[..9]) != candidate[9])
            {
                return IsbnProblem.Isbn10CheckDigit;
            }

            normalized = candidate;
            return IsbnProblem.None;
        }

        if (candidate.Length == 13 && candidate.All(char.IsAsciiDigit))
        {
            if (!candidate.StartsWith("978", StringComparison.Ordinal) && !candidate.StartsWith("979", StringComparison.Ordinal))
            {
                return IsbnProblem.Isbn13Prefix;
            }

            if (Isbn13CheckDigit(candidate[..12]) != candidate[12])
            {
                return IsbnProblem.Isbn13CheckDigit;
            }

            normalized = candidate;
            return IsbnProblem.None;
        }

        return IsbnProblem.Length;
    }

    /// <summary>The field error for <paramref name="problem"/>; <c>null</c> for <see cref="IsbnProblem.None"/>.</summary>
    public static string? Message(IsbnProblem problem) => problem switch
    {
        IsbnProblem.Length => "An ISBN has 10 or 13 digits (ISBN-10 may end in X).",
        IsbnProblem.Isbn10CheckDigit => "That ISBN-10’s check digit doesn’t match. Check for a typo.",
        IsbnProblem.Isbn13CheckDigit => "That ISBN-13’s check digit doesn’t match. Check for a typo.",
        IsbnProblem.Isbn13Prefix => "An ISBN-13 starts with 978 or 979.",
        _ => null,
    };

    /// <summary>Whether <paramref name="input"/> is empty or a valid ISBN — the client's field rule.</summary>
    public static bool IsValidOrEmpty(string? input) => TryNormalize(input, out _);

    /// <summary>The other form of a normalised ISBN for search: ISBN-10 ↔ <c>978</c> ISBN-13; <c>null</c> when none.</summary>
    public static string? Counterpart(string normalized)
    {
        if (normalized.Length == 10)
        {
            var body = "978" + normalized[..9];
            return body + Isbn13CheckDigit(body);
        }

        if (normalized.Length == 13 && normalized.StartsWith("978", StringComparison.Ordinal))
        {
            var body = normalized[3..12];
            return body + Isbn10CheckDigit(body);
        }

        return null;
    }

    private static bool IsIsbn10Shape(string value)
    {
        for (var i = 0; i < 9; i++)
        {
            if (!char.IsAsciiDigit(value[i]))
            {
                return false;
            }
        }

        return char.IsAsciiDigit(value[9]) || value[9] == 'X';
    }

    private static char Isbn10CheckDigit(string nineDigits)
    {
        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            sum += (10 - i) * (nineDigits[i] - '0');
        }

        var check = (11 - (sum % 11)) % 11;
        return check == 10 ? 'X' : (char)('0' + check);
    }

    private static char Isbn13CheckDigit(string twelveDigits)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            sum += (i % 2 == 0 ? 1 : 3) * (twelveDigits[i] - '0');
        }

        return (char)('0' + ((10 - (sum % 10)) % 10));
    }
}

/// <summary>What <see cref="IsbnRules.Check"/> found wrong with an ISBN; <see cref="None"/> when it is valid or empty.</summary>
public enum IsbnProblem
{
    None,
    Length,
    Isbn10CheckDigit,
    Isbn13CheckDigit,
    Isbn13Prefix,
}
