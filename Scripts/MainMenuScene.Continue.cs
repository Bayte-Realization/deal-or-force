// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class MainMenuScene
{
    private VBoxContainer _continueRows;
    private int _continueIndex;
    private Control _continueCard, _continueDivider;

    private SaveMetadata SetUpContinue(VBoxContainer rows)
    {
        _continueRows = rows;
        _continueIndex = rows.GetChildCount();
        return RefreshContinue();
    }

    private SaveMetadata RefreshContinue()
    {
        try
        {
            var latest = LatestMenuSave();
            Unmount(_continueCard);
            Unmount(_continueDivider);
            if (latest == null) return null;
            _continueCard = ContinueCard(latest);
            _continueDivider = ChromePlateArt.CreateEngravedMedallionDivider("HeroMedallionDivider", 1f, 12f);
            _continueRows.AddChild(_continueCard);
            _continueRows.AddChild(_continueDivider);
            _continueRows.MoveChild(_continueCard, _continueIndex);
            _continueRows.MoveChild(_continueDivider, _continueIndex + 1);
            return latest;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[menu] Save scan failed: {ex.GetType().Name}");
            return null;
        }
    }

    private void Unmount(Control card)
    {
        if (card == null || !IsInstanceValid(card)) return;
        _continueRows.RemoveChild(card);
        card.QueueFree();
    }

    private PanelContainer ContinueCard(SaveMetadata latestSave)
    {
        var heroCard = new PanelContainer { Name = "HeroContinueCard", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        heroCard.AddThemeStyleboxOverride("panel", ChromePlateArt.BuildCardWrapperStyle(14, 10, 14, 10) ?? MenuChromeTheme.GradientPlateBox(
            MenuChromeTheme.PlateHover, MenuChromeTheme.PlateBottom, MenuChromeTheme.Brass,
            innerTopLine: new Color(MenuChromeTheme.Highlight, 0.08f), borderThickness: 1));

        var heroCol = new VBoxContainer();
        heroCol.AddThemeConstantOverride("separation", 4);
        heroCard.AddChild(heroCol);

        var heroTop = new HBoxContainer();
        heroTop.AddThemeConstantOverride("separation", 8);
        heroCol.AddChild(heroTop);

        var flagTex = !string.IsNullOrEmpty(latestSave.NationTag) ? DealOrForceGame.FlagTextureFor(latestSave.NationTag) : null;
        if (flagTex is not null)
        {
            var flagRect = new TextureRect
            {
                Texture = flagTex,
                CustomMinimumSize = new Vector2(28, 18),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                SizeFlagsVertical = SizeFlags.ShrinkCenter
            };
            heroTop.AddChild(flagRect);
        }

        var heroTitle = new Label
        {
            Text = Loc.Get("shell.hero_continue_title"),
            ClipText = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        heroTitle.SetMeta(SourceMeta, "shell.hero_continue_title");
        MenuChromeTheme.StyleExistingLabel(heroTitle, 12, MenuChromeTheme.BrassHi, serif: false, bold: true);
        heroTop.AddChild(heroTitle);

        var heroDesc = new Label
        {
            Text = latestSave.ContinueLine(),
            ClipText = true
        };
        MenuChromeTheme.StyleExistingLabel(heroDesc, 13, MenuChromeTheme.Paper, serif: true);
        heroCol.AddChild(heroDesc);

        var continueBtn = MenuAction("Continue", () => Enter(MenuIntent.LoadLatest),
            IsMobileOrTouchPlatform ? TouchPrimaryHeight : 44, true);
        ChromePlateArt.ApplyMenuButtonIcon(continueBtn, "icon_menu_continue");
        heroCol.AddChild(continueBtn);
        return heroCard;
    }
}
