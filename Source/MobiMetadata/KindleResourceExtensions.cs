namespace MobiMetadata;

public static class KindleResourceExtensions
{
    public static bool TryGetKindleEmbedIndex(this string? reference, out uint resourceIndex)
    {
        resourceIndex = 0;
        if (!reference.TryReadKindleNumber("kindle:embed:", out var number)) return false;
        resourceIndex = number - 1;
        return true;
    }

    internal static bool TryReadKindleNumber(this string? reference, string prefix, out uint number)
    {
        number = 0;
        if (reference == null || !reference.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;

        var digits = reference.AsSpan(prefix.Length);
        var query = digits.IndexOf('?');
        if (query >= 0) digits = digits[..query];
        foreach (var character in digits)
        {
            var digit = "0123456789ABCDEFGHIJKLMNOPQRSTUV".IndexOf(char.ToUpperInvariant(character));
            if (digit < 0 || number > uint.MaxValue / 32) return false;
            number = number * 32 + (uint)digit;
        }
        return number != 0;
    }
}
