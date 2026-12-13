using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace Dailyring;

/// <summary>
/// A per-user Windows Task Scheduler task (no admin needed) that runs "Dailyring.exe --auto"
/// every hour at :05. Each run only opens the hidden browser if a game is due.
/// </summary>
static class Scheduler
{
    const string TaskName = "Dailyring";
    const int MinuteOfHour = 5;

    public static bool IsEnabled() => Run("/query", "/tn", TaskName).ExitCode == 0;

    /// <summary>The first hourly run at or after <paramref name="t"/>.</summary>
    public static DateTimeOffset NextSlot(DateTimeOffset t)
    {
        var local = t.ToLocalTime();
        var slot = new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, MinuteOfHour, 0, local.Offset);
        return slot >= local ? slot : slot.AddHours(1);
    }

    public static void Enable()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("Can't find the app's own path.");
        string user = WindowsIdentity.GetCurrent().Name;
        string start = $"{DateTime.Today:yyyy-MM-dd}T00:{MinuteOfHour:00}:00";

        // StartWhenAvailable: if the PC was off or asleep at a run time, run as soon as it's back.
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>Dailyring: daily check-in for Genshin Impact and Marvel Snap, in the background. Only does work when a game is due.</Description>
              </RegistrationInfo>
              <Triggers>
                <CalendarTrigger>
                  <Repetition>
                    <Interval>PT1H</Interval>
                    <Duration>P1D</Duration>
                    <StopAtDurationEnd>false</StopAtDurationEnd>
                  </Repetition>
                  <StartBoundary>{start}</StartBoundary>
                  <Enabled>true</Enabled>
                  <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>
                </CalendarTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT15M</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(exe)}</Command>
                  <Arguments>--auto</Arguments>
                  <WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(exe)!)}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;

        string file = Path.Combine(Path.GetTempPath(), $"Dailyring-{Guid.NewGuid():N}.xml");
        File.WriteAllText(file, xml, Encoding.Unicode);
        try
        {
            var (code, output) = Run("/create", "/tn", TaskName, "/xml", file, "/f");
            if (code != 0) throw new InvalidOperationException(output.Trim());
        }
        finally
        {
            File.Delete(file);
        }
    }

    public static void Disable() => Run("/delete", "/tn", TaskName, "/f");

    static (int ExitCode, string Output) Run(params string[] args)
    {
        var psi = new ProcessStartInfo("schtasks.exe")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output);
    }
}
