using System;
using System.Collections.Generic;
using ClovePet.Core.Domain;
using Godot;

namespace ClovePet.UI;

public sealed record TraySkillItem(string SkillId, string DisplayName, bool IsEnabled);

/// <summary>
/// Windows system tray integration built on Godot 4's native <see cref="StatusIndicator"/>
/// and <see cref="PopupMenu"/> for Show/Hide Pet, Autonomy Mode switching, Pixel Scale,
/// Skill permission toggles, lazy live runtime status, and clean Exit.
/// </summary>
public partial class SystemTrayController : Node
{
    private const int StatusItemId = 1;
    private const int ToggleVisibilityItemId = 2;
    private const int AutonomyFreeItemId = 10;
    private const int AutonomyQuietItemId = 11;
    private const int AutonomyFocusItemId = 12;
    private const int PixelScaleBaseItemId = 100;
    private const int SkillItemBaseId = 200;
    private const int EmptySkillItemId = 199;
    private const int ExitItemId = 99;

    private readonly List<TraySkillItem> _skillItems = new();
    private StatusIndicator? _statusIndicator;
    private PopupMenu? _menu;
    private PopupMenu? _pixelScaleMenu;
    private PopupMenu? _skillsMenu;

    public event Action? ToggleVisibilityRequested;

    public event Action<AutonomyMode>? AutonomyModeSelected;

    public event Action<int>? PixelScaleSelected;

    public event Action<string, bool>? SkillPermissionToggled;

    public event Action? MenuAboutToPopup;

    public event Action? ExitRequested;

    public override void _Ready()
    {
        _menu = new PopupMenu
        {
            Name = "TrayPopupMenu"
        };

        _menu.AddItem("Status: Visible | Mode: Free", StatusItemId);
        _menu.SetItemDisabled(_menu.GetItemIndex(StatusItemId), true);
        _menu.AddSeparator();

        _menu.AddItem("Hide Pet", ToggleVisibilityItemId);
        _menu.AddSeparator("Autonomy Mode");

        _menu.AddRadioCheckItem("Free", AutonomyFreeItemId);
        _menu.AddRadioCheckItem("Quiet", AutonomyQuietItemId);
        _menu.AddRadioCheckItem("Focus", AutonomyFocusItemId);
        _menu.AddSeparator();

        _pixelScaleMenu = new PopupMenu
        {
            Name = "PixelScaleSubmenu"
        };
        for (var scale = AppSettings.MinPixelScale; scale <= AppSettings.MaxPixelScale; scale++)
        {
            _pixelScaleMenu.AddRadioCheckItem($"{scale}x", PixelScaleBaseItemId + scale);
        }

        _pixelScaleMenu.IdPressed += OnPixelScaleMenuIdPressed;
        _menu.AddChild(_pixelScaleMenu);
        _menu.AddSubmenuNodeItem("Pixel Scale", _pixelScaleMenu);

        _skillsMenu = new PopupMenu
        {
            Name = "SkillsSubmenu"
        };
        _skillsMenu.AddItem("(No skills registered)", EmptySkillItemId);
        _skillsMenu.SetItemDisabled(0, true);
        _skillsMenu.IdPressed += OnSkillsMenuIdPressed;
        _menu.AddChild(_skillsMenu);
        _menu.AddSubmenuNodeItem("Skills", _skillsMenu);

        _menu.AddSeparator();
        _menu.AddItem("Exit ClovePet", ExitItemId);
        _menu.IdPressed += OnMenuIdPressed;
        _menu.AboutToPopup += OnMenuAboutToPopup;
        AddChild(_menu);

        _statusIndicator = new StatusIndicator
        {
            Name = "TrayStatusIndicator",
            Tooltip = "ClovePet",
            Icon = LoadTrayIcon(),
            Visible = true
        };
        AddChild(_statusIndicator);

        // Bind the popup menu after both nodes are inside the SceneTree.
        _statusIndicator.Menu = _statusIndicator.GetPathTo(_menu);
        _statusIndicator.Pressed += OnTrayIconPressed;
    }

    public override void _ExitTree()
    {
        if (_pixelScaleMenu is not null)
        {
            _pixelScaleMenu.IdPressed -= OnPixelScaleMenuIdPressed;
        }

        if (_skillsMenu is not null)
        {
            _skillsMenu.IdPressed -= OnSkillsMenuIdPressed;
        }

        if (_menu is not null)
        {
            _menu.IdPressed -= OnMenuIdPressed;
            _menu.AboutToPopup -= OnMenuAboutToPopup;
        }

        if (_statusIndicator is not null)
        {
            _statusIndicator.Pressed -= OnTrayIconPressed;
            _statusIndicator.Visible = false;
        }
    }

    public void UpdateState(bool isPetVisible, AutonomyMode mode, int pixelScale, string statusSummary)
    {
        if (_menu is null || _statusIndicator is null)
        {
            return;
        }

        UpdateStatusText(statusSummary);

        var toggleIdx = _menu.GetItemIndex(ToggleVisibilityItemId);
        if (toggleIdx >= 0)
        {
            _menu.SetItemText(toggleIdx, isPetVisible ? "Hide Pet" : "Show Pet");
        }

        SetRadioChecked(_menu, AutonomyFreeItemId, mode == AutonomyMode.Free);
        SetRadioChecked(_menu, AutonomyQuietItemId, mode == AutonomyMode.Quiet);
        SetRadioChecked(_menu, AutonomyFocusItemId, mode == AutonomyMode.Focus);

        if (_pixelScaleMenu is not null)
        {
            for (var scale = AppSettings.MinPixelScale; scale <= AppSettings.MaxPixelScale; scale++)
            {
                SetRadioChecked(_pixelScaleMenu, PixelScaleBaseItemId + scale, scale == pixelScale);
            }
        }
    }

    public void UpdateStatusText(string statusSummary)
    {
        if (_menu is null || _statusIndicator is null)
        {
            return;
        }

        _statusIndicator.Tooltip = $"ClovePet — {statusSummary}";

        var statusIdx = _menu.GetItemIndex(StatusItemId);
        if (statusIdx >= 0)
        {
            _menu.SetItemText(statusIdx, $"Status: {statusSummary}");
        }
    }

    public void UpdateSkills(IReadOnlyList<TraySkillItem> skills)
    {
        if (_skillsMenu is null)
        {
            return;
        }

        _skillItems.Clear();
        _skillsMenu.Clear();

        if (skills.Count == 0)
        {
            _skillsMenu.AddItem("(No skills registered)", EmptySkillItemId);
            _skillsMenu.SetItemDisabled(0, true);
            return;
        }

        for (var i = 0; i < skills.Count; i++)
        {
            var skill = skills[i];
            _skillItems.Add(skill);
            var itemId = SkillItemBaseId + i;
            _skillsMenu.AddCheckItem(skill.DisplayName, itemId);
            _skillsMenu.SetItemChecked(i, skill.IsEnabled);
        }
    }

    private static void SetRadioChecked(PopupMenu menu, int itemId, bool isChecked)
    {
        var index = menu.GetItemIndex(itemId);
        if (index >= 0)
        {
            menu.SetItemChecked(index, isChecked);
        }
    }

    private void OnMenuAboutToPopup()
    {
        MenuAboutToPopup?.Invoke();
    }

    private void OnTrayIconPressed(long mouseButton, Vector2I mousePosition)
    {
        var button = (MouseButton)mouseButton;
        if (button == MouseButton.Left)
        {
            ToggleVisibilityRequested?.Invoke();
        }
        else if (button == MouseButton.Right)
        {
            MenuAboutToPopup?.Invoke();
        }
    }

    private void OnPixelScaleMenuIdPressed(long id)
    {
        var scale = (int)id - PixelScaleBaseItemId;
        if (scale >= AppSettings.MinPixelScale && scale <= AppSettings.MaxPixelScale)
        {
            PixelScaleSelected?.Invoke(scale);
        }
    }

    private void OnSkillsMenuIdPressed(long id)
    {
        var index = (int)id - SkillItemBaseId;
        if (index < 0 || index >= _skillItems.Count)
        {
            return;
        }

        var item = _skillItems[index];
        var nextEnabled = !item.IsEnabled;
        _skillItems[index] = item with { IsEnabled = nextEnabled };

        if (_skillsMenu is not null)
        {
            var menuIdx = _skillsMenu.GetItemIndex((int)id);
            if (menuIdx >= 0)
            {
                _skillsMenu.SetItemChecked(menuIdx, nextEnabled);
            }
        }

        SkillPermissionToggled?.Invoke(item.SkillId, nextEnabled);
    }

    private void OnMenuIdPressed(long id)
    {
        switch ((int)id)
        {
            case ToggleVisibilityItemId:
                ToggleVisibilityRequested?.Invoke();
                break;

            case AutonomyFreeItemId:
                AutonomyModeSelected?.Invoke(AutonomyMode.Free);
                break;

            case AutonomyQuietItemId:
                AutonomyModeSelected?.Invoke(AutonomyMode.Quiet);
                break;

            case AutonomyFocusItemId:
                AutonomyModeSelected?.Invoke(AutonomyMode.Focus);
                break;

            case ExitItemId:
                ExitRequested?.Invoke();
                break;
        }
    }

    private static Texture2D LoadTrayIcon()
    {
        if (ResourceLoader.Exists("res://icon.svg"))
        {
            var icon = ResourceLoader.Load<Texture2D>("res://icon.svg");
            if (icon is not null)
            {
                return icon;
            }
        }

        var fallback = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
        fallback.Fill(new Color(0.28f, 0.72f, 0.48f, 1.0f));
        return ImageTexture.CreateFromImage(fallback);
    }
}
