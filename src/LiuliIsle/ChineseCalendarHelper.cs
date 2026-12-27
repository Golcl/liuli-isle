using System.Globalization;

namespace LiuliIsle;

/// <summary>
/// 农历与节令换算：基于系统 ChineseLunisolarCalendar 计算农历月日，节气用太阳视黄经求根（北京时间 UTC+8），
/// 叠加常见公历 / 农历节日。超出农历支持范围（1901-02-19 ~ 2101-01-28）时优雅降级为空文本。
/// </summary>
public static class ChineseCalendarHelper
{
    static readonly ChineseLunisolarCalendar LunarCal = new();
    static readonly object SyncRoot = new();
    static readonly Dictionary<int, Dictionary<DateTime, string>> SolarTermCache = new();

    static readonly string[] FullWeekdays = { "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六" };
    static readonly string[] MonthNames =
    {
        "", "正月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "冬月", "腊月",
    };
    static readonly string[] DayNames =
    {
        "", "初一", "初二", "初三", "初四", "初五", "初六", "初七", "初八", "初九", "初十",
        "十一", "十二", "十三", "十四", "十五", "十六", "十七", "十八", "十九", "二十",
        "廿一", "廿二", "廿三", "廿四", "廿五", "廿六", "廿七", "廿八", "廿九", "三十",
    };

    static readonly Dictionary<string, string> SolarFestivals = new(StringComparer.Ordinal)
    {
        ["01-01"] = "元旦",
        ["02-14"] = "情人节",
        ["03-08"] = "妇女节",
        ["05-01"] = "劳动节",
        ["06-01"] = "儿童节",
        ["10-01"] = "国庆节",
        ["12-25"] = "圣诞节",
    };

    static readonly (string Name, int Month, int ApproxDay, double Longitude)[] TermDefs =
    {
        ("小寒", 1, 5, 285), ("大寒", 1, 20, 300), ("立春", 2, 4, 315), ("雨水", 2, 19, 330),
        ("惊蛰", 3, 6, 345), ("春分", 3, 21, 0), ("清明", 4, 5, 15), ("谷雨", 4, 20, 30),
        ("立夏", 5, 6, 45), ("小满", 5, 21, 60), ("芒种", 6, 6, 75), ("夏至", 6, 21, 90),
        ("小暑", 7, 7, 105), ("大暑", 7, 23, 120), ("立秋", 8, 8, 135), ("处暑", 8, 23, 150),
        ("白露", 9, 8, 165), ("秋分", 9, 23, 180), ("寒露", 10, 8, 195), ("霜降", 10, 23, 210),
        ("立冬", 11, 7, 225), ("小雪", 11, 22, 240), ("大雪", 12, 7, 255), ("冬至", 12, 22, 270),
    };

    static DateTime MinDate => LunarCal.MinSupportedDateTime.Date;
    static DateTime MaxDate => LunarCal.MaxSupportedDateTime.Date;

    public static string FormatSolarWithWeekday(DateTime date)
        => $"{date.Month}月{date.Day}日, {FullWeekdays[(int)date.DayOfWeek]}";

    /// <summary>顶部第二行：农历月名 + 农历日名（例如「冬月十九」）。</summary>
    public static string GetLunarFullText(DateTime date)
    {
        if (!TryGetLunar(date, out int realMonth, out bool isLeap, out int day)) return "";
        return (isLeap ? "闰" : "") + MonthNames[realMonth] + DayNames[Math.Clamp(day, 1, 30)];
    }

    /// <summary>日期格第二行文字，isSpecial 表示节日/节气（可用强调色显示）。</summary>
    public static string GetDaySubLabel(DateTime date, out bool isSpecial)
    {
        isSpecial = false;
        date = date.Date;

        string key = date.ToString("MM-dd", CultureInfo.InvariantCulture);
        if (SolarFestivals.TryGetValue(key, out var solarFestival))
        {
            isSpecial = true;
            return solarFestival;
        }

        var terms = GetSolarTermsForYear(date.Year);
        if (terms.TryGetValue(date, out var term))
        {
            isSpecial = true;
            return term;
        }

        if (!TryGetLunar(date, out int realMonth, out bool isLeap, out int day)) return "";

        if (!isLeap)
        {
            string? lunarFest = (realMonth, day) switch
            {
                (1, 1) => "春节",
                (1, 15) => "元宵节",
                (5, 5) => "端午节",
                (7, 7) => "七夕",
                (8, 15) => "中秋节",
                (9, 9) => "重阳节",
                (12, 8) => "腊八节",
                _ => null,
            };
            if (lunarFest != null)
            {
                isSpecial = true;
                return lunarFest;
            }
        }

        if (date < MaxDate && TryGetLunar(date.AddDays(1), out int nextMonth, out bool nextLeap, out int nextDay)
            && nextMonth == 1 && !nextLeap && nextDay == 1)
        {
            isSpecial = true;
            return "除夕";
        }

        return day == 1 ? (isLeap ? "闰" : "") + MonthNames[realMonth] : DayNames[Math.Clamp(day, 1, 30)];
    }

    static bool TryGetLunar(DateTime date, out int realMonth, out bool isLeap, out int day)
    {
        realMonth = 0; isLeap = false; day = 0;
        date = date.Date;
        if (date < MinDate || date > MaxDate) return false;
        try
        {
            int year = LunarCal.GetYear(date);
            int rawMonth = LunarCal.GetMonth(date);
            int leapMonth = LunarCal.GetLeapMonth(year, LunarCal.GetEra(date));
            isLeap = leapMonth > 0 && rawMonth == leapMonth;
            realMonth = leapMonth > 0 && rawMonth > leapMonth ? rawMonth - 1 : (isLeap ? leapMonth - 1 : rawMonth);
            if (realMonth < 1 || realMonth > 12) return false;
            day = LunarCal.GetDayOfMonth(date);
            return day is >= 1 and <= 30;
        }
        catch
        {
            return false;
        }
    }

    static Dictionary<DateTime, string> GetSolarTermsForYear(int year)
    {
        if (year < 1901 || year > 2100) return new Dictionary<DateTime, string>();
        lock (SyncRoot)
        {
            if (SolarTermCache.TryGetValue(year, out var cached)) return cached;
            var map = new Dictionary<DateTime, string>();
            foreach (var def in TermDefs)
            {
                var approxUtc = new DateTime(year, def.Month, def.ApproxDay, 12, 0, 0, DateTimeKind.Utc).AddHours(-8);
                var prev = approxUtc.AddDays(-4);
                double prevDiff = SolarAngleDiff(prev, def.Longitude);
                for (var t = prev.AddHours(6); t <= approxUtc.AddDays(4); t = t.AddHours(6))
                {
                    double diff = SolarAngleDiff(t, def.Longitude);
                    if (prevDiff <= 0 && diff >= 0)
                    {
                        var lo = prev;
                        var hi = t;
                        for (int k = 0; k < 42; k++)
                        {
                            var mid = lo.AddTicks((hi - lo).Ticks / 2);
                            if (SolarAngleDiff(mid, def.Longitude) < 0) lo = mid; else hi = mid;
                        }
                        map[hi.AddHours(8).Date] = def.Name;
                        break;
                    }
                    prev = t;
                    prevDiff = diff;
                }
            }
            SolarTermCache[year] = map;
            return map;
        }
    }

    static double SolarAngleDiff(DateTime utc, double target)
    {
        double lon = ApparentSolarLongitudeDegrees(utc);
        double d = (lon - target) % 360;
        if (d > 180) d -= 360;
        if (d < -180) d += 360;
        return d;
    }

    static double ApparentSolarLongitudeDegrees(DateTime utc)
    {
        double jd = (utc - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays + 2451545.0;
        double n = jd - 2451545.0;
        double L = (280.460 + 0.9856474 * n) % 360;
        double g = (357.528 + 0.9856003 * n) % 360;
        if (L < 0) L += 360;
        if (g < 0) g += 360;
        double gr = g * Math.PI / 180.0;
        double lambda = L + 1.915 * Math.Sin(gr) + 0.020 * Math.Sin(2 * gr) + 0.0003 * Math.Sin(3 * gr);
        lambda %= 360;
        return lambda < 0 ? lambda + 360 : lambda;
    }
}