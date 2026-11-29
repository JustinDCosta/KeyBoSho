using KeyboardStudio.Core.Model;

namespace KeyboardStudio.Core.Remapping;

/// <param name="Primary">Profile whose mappings apply.</param>
/// <param name="Inherited">Active profile layered underneath, when the primary profile includes it.</param>
/// <param name="MatchedApp">Executable that caused an application profile to apply, if any.</param>
public sealed record ResolvedProfile(Profile Primary, Profile? Inherited, string? MatchedApp);

public static class ProfileResolver
{
    /// <summary>Chooses the profile for the given foreground executable name (e.g. "code.exe").</summary>
    public static ResolvedProfile Resolve(SettingsDocument doc, string? processName)
    {
        var active = doc.ActiveProfile;
        if (!string.IsNullOrEmpty(processName))
        {
            foreach (var p in doc.Profiles)
            {
                if (!p.Applications.Contains(processName, StringComparer.OrdinalIgnoreCase)) continue;
                var inherited = p.IncludeActiveProfile && p.Id != active.Id ? active : null;
                return new ResolvedProfile(p, inherited, processName.ToLowerInvariant());
            }
        }

        return new ResolvedProfile(active, null, null);
    }
}
