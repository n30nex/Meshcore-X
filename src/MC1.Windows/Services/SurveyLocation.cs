using MC1.Core.Services;

namespace MC1.Windows.Services;

/// <summary>The optional mobile provider exists only while the foreground activity is attached.</summary>
public interface ISurveyGps
{
    void Start(Action<SurveyPosition, long, double> fix, Action<string> interrupted);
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
