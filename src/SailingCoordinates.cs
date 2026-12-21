using System;

namespace SailingEra;

internal static class SailingCoordinates
{
    // Steam Build 12609440 的 MapUtils 使用同一個單精度常數換算 X 與 Z。
    // 航行視窗以 F0 顯示絕對值，原版 NumberFormatter 的中點進位。
    private const double UnitsPerDegree=364.088897705078125;

    internal static string Format(double x,double z)
    {
        if (!(x is >=-65536 and <=65536 && z is >=-32768 and <=32768)) return "";
        int longitude=(int)Math.Round(Math.Abs(x)/UnitsPerDegree,MidpointRounding.AwayFromZero);
        int latitude=(int)Math.Round(Math.Abs(z)/UnitsPerDegree,MidpointRounding.AwayFromZero);
        return FormattableString.Invariant($"{(x<0?'W':'E')}{longitude},{(z<0?'S':'N')}{latitude}");
    }
}
