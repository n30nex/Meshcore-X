using MC1.Core.Services;

namespace MC1.Windows.Services;

/// <summary>GPS is foreground-only unless the user opts in for this recording on a supported phone.</summary>
public interface ISurveyGps
{
    void Start(Action<SurveyPosition, long, double> fix, Action<string> interrupted, bool screenOff = false);
    void Stop();
}

public static class SurveyLocation
{
    public static ISurveyGps? Phone { get; set; }

    internal static ISurveyGps? Provider
    {
        get
        {
#if WINDOWS
            return Desktop;
#else
            return Phone;
#endif
        }
    }
#if WINDOWS
    private static readonly ISurveyGps Desktop = new Platform.Windows.SurveyGps();
#endif
}
