using Godot;
using System.Threading.Tasks;

namespace DealOrForce;

public partial class ExportVerification
{
    private async Task VerifyCreditsGestures(MainMenuScene menu)
    {
        Check(menu.FindChild("SensitiveEventsNotice", true, false) is null, "menu does not claim neutrality");
        menu.Call("ShowCredits");
        await Wait(.4);
        var scroll = menu.FindChild("CreditsScroll", true, false) as ScrollContainer;
        Check(scroll is not null && scroll.IsVisibleInTree(), "credits pane opened");
        if (scroll is null) return;
        var thanks = scroll.FindChild("CreditsTeamThanks", true, false) as Label;
        Check(thanks is not null && thanks.IsVisibleInTree() &&
              thanks.Text == Simulation.Loc.Get("credits.thanks.team") && thanks.Text.Contains("Mirlong"),
            "credits show the localized Bayte Realization acknowledgements");
        var bar = scroll.GetVScrollBar();
        Check(bar.IsVisibleInTree() && bar.MaxValue > bar.Page, "credits scroll bar remains available");
        await Capture("credits-top");
        var viewport = menu.GetViewport();
        var centre = scroll.GetGlobalRect().GetCenter();
        void Touch(Vector2 p, bool down) =>
            viewport.PushInput(new InputEventScreenTouch { Index = 0, Position = p, Pressed = down }, true);
        void Drag(Vector2 start, Vector2 delta)
        {
            Touch(start, true);
            for (int step = 1; step <= 5; step++)
                viewport.PushInput(new InputEventScreenDrag { Index = 0, Position = start + step * delta / 5,
                    Relative = delta / 5 }, true);
            Touch(start + delta, false);
        }
        scroll.ScrollVertical = 0;
        Drag(centre, new Vector2(0, -3));
        Check(scroll.ScrollVertical == 0, "minor movement leaves credits still");
        Drag(centre, new Vector2(0, -120));
        var after = scroll.ScrollVertical;
        Check(after > 30, $"swipe on credits content scrolls down ({after}px)");
        Drag(centre, new Vector2(0, 100));
        Check(scroll.ScrollVertical < after, "reverse swipe on content scrolls back");
        Touch(centre, true);
        Touch(centre, false);
        bar.Value = 90;
        Check(scroll.ScrollVertical == 90, "native credits scroll bar still drives the pane");
        await Wait(.24);
        await Capture("credits-scrolled");
        menu.Call("HideCredits");
        await Wait(.1);
        Check(!scroll.IsVisibleInTree(), "credits can close after a swipe");
    }
}
