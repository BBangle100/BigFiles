using System.Globalization;

namespace BigFiles.Services;

/// <summary>Единый формат размера: КБ / МБ / ГБ / ТБ.</summary>
public static class SizeFmt
{
    public static string Format(long b)
    {
        if (b < 0) b = 0;
        var c = CultureInfo.CurrentCulture;
        if (b >= 1L << 40) return string.Format(c, "{0:N2} {1}", b / (double)(1L << 40), Loc.T("UnitTB"));
        if (b >= 1L << 30) return string.Format(c, "{0:N2} {1}", b / (double)(1L << 30), Loc.T("UnitGB"));
        if (b >= 1L << 20) return string.Format(c, "{0:N0} {1}", b / (double)(1L << 20), Loc.T("UnitMB"));
        return string.Format(c, "{0:N0} {1}", b / 1024.0, Loc.T("UnitKB"));
    }
}
