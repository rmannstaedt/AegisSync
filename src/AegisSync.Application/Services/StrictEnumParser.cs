namespace AegisSync.Application;

public static class StrictEnumParser
{
    public static T Parse<T>(string? value, string fieldName)
        where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !Enum.GetNames<T>().Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Invalid '{fieldName}' value '{value}'. Expected one of: {string.Join(", ", Enum.GetNames<T>())}.");
        }

        return Enum.Parse<T>(value, ignoreCase: true);
    }

    public static bool TryParse<T>(string? value, out T parsed)
        where T : struct, Enum
    {
        if (!string.IsNullOrWhiteSpace(value) &&
            Enum.GetNames<T>().Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            parsed = Enum.Parse<T>(value, ignoreCase: true);
            return true;
        }

        parsed = default;
        return false;
    }
}
