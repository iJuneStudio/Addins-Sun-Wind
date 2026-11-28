using System;

namespace SunWindStudy;

internal enum WindMode { ThaiByDate, Rainy, Cool, Hot, HourlyEpw }

internal static class ThaiSeasonalWind
{
    // Mid-month boundaries approximate the climatological seasons described by TMD.
    public static WindMode Resolve(WindMode mode, DateTime date)
    {
        if (mode != WindMode.ThaiByDate) return mode;
        int monthDay = date.Month * 100 + date.Day;
        if (monthDay >= 515 && monthDay < 1015) return WindMode.Rainy;
        if (monthDay >= 215 && monthDay < 515) return WindMode.Hot;
        return WindMode.Cool;
    }

    // Equal illustrative inlet speeds isolate the effect of bearing in an A/B study.
    public static Wind? Scenario(WindMode season) => season switch
    {
        WindMode.Rainy => new Wind(225, 3),
        WindMode.Cool => new Wind(45, 3),
        WindMode.Hot => new Wind(135, 3),
        _ => null
    };

    public static string Label(WindMode season) => season switch
    {
        WindMode.Rainy => "Thai rainy · SW monsoon",
        WindMode.Cool => "Thai cool · NE monsoon",
        WindMode.Hot => "Thai hot · SE scenario",
        _ => "EPW hour"
    };
}
