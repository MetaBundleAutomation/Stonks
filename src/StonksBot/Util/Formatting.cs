using System.Globalization;

namespace StonksBot.Util;

public static class Formatting
{
    public static string Percent(decimal value)
    {
        var sign = value >= 0 ? "+" : "";
        return sign + value.ToString("0.00", CultureInfo.InvariantCulture) + "%";
    }

    public static string Price(decimal value)
    {
        return value.ToString("0.00", CultureInfo.InvariantCulture);
    }
}
