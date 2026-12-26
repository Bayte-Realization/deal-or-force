using System;

namespace DealOrForce.Simulation.Shell;

/// <summary>Fit touch help beside XP, or just below the army drawer tabs.</summary>
internal readonly record struct TouchGuideLayout(ShellRect Hint, ShellRect Toggle, ShellRect Next)
{
    public const float ButtonSize = 44f;
    private const float Gap = 4f;
    private const float MinimumHintWidth = 136f;

    public static bool NeedsMapRow(ShellLayoutProfile profile, ShellRect xp) =>
        profile.TouchModeBar.X - xp.Right < MinimumHintWidth + 2 * ButtonSize + 4 * Gap;

    public static TouchGuideLayout Fit(ShellLayoutProfile profile, ShellRect xp, bool navigation, bool pinned)
    {
        var belowXp = navigation && NeedsMapRow(profile, xp);
        var edge = belowXp ? MathF.Min(profile.NewsCard.X, profile.TouchModeBar.X) : profile.TouchModeBar.X;
        var toggleX = edge - Gap - ButtonSize;
        var nextX = toggleX - Gap - ButtonSize;
        var right = (pinned ? nextX : toggleX) - Gap;
        var left = xp.Right + Gap;
        var y = profile.TopPlate.Bottom + 2f;
        var height = ButtonSize;
        if (belowXp)
        {
            // The maximum interface size can leave only 18 px beside XP.
            // Use the area below it while no dossier occupies that space.
            left = xp.X;
            y = xp.Bottom + 2f;
        }
        else if (!navigation)
        {
            var tabs = ShellPlanningDock.TouchOrders(profile, profile.LeftPanel, profile.Strip,
                false, false, false, false, true, 0, 0).Tabs;
            left = tabs.Right + Gap;
            if (tabs.Y >= profile.DatePlate.Bottom)
            {
                // On the narrowest canvases the tabs themselves moved down.
                left = profile.TopPlate.X + 8f;
                y = profile.DatePlate.Y;
            }
            // A short phone leaves one line between the army tabs and a
            // dossier. Keep the two buttons at full size to its right.
            else if (nextX - Gap - left < 200f)
            {
                left = profile.TopPlate.X + 8f;
                y = tabs.Bottom + 2f;
                height = MathF.Min(ButtonSize, profile.LeftPanel.Y - y);
            }
        }
        var width = MathF.Min(height < ButtonSize ? 540f : 400f, right - left);
        return new(new ShellRect(right - width, y, width, height),
            new ShellRect(toggleX, y, ButtonSize, ButtonSize),
            new ShellRect(nextX, y, ButtonSize, ButtonSize));
    }
}
