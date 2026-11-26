using System;
using ClovePet.Core.Domain;
using Godot;

namespace ClovePet.UI;

/// <summary>
/// Windows system tray integration built on Godot 4's native <see cref="StatusIndicator"/>
/// and <see cref="PopupMenu"/> for Show/Hide Pet, Autonomy Mode switching, runtime status,
/// and clean Exit.
/// </summary>
public partial class SystemTrayController : Node
{
    private const int StatusItemId = 1;
    private const int ToggleVisibilityItemId = 2;
    private const int AutonomyFreeItemId = 10;
    private const int AutonomyQuietItemId = 11;
    private const int AutonomyFocusItemId = 12;
    private const int ExitItemId = 99;

    private StatusIndicator? _statusIndicator;
    private PopupMenu? _menu;

    public event Action? ToggleVisibilityRequested;

    public event Action<AutonomyMode>? AutonomyModeSelected;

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

        _menu.AddItem("Exit ClovePet", ExitItemId);
        _menu.IdPressed += OnMenuIdPressed;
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
        if (_menu is not null)
        {
            _menu.IdPressed -= OnMenuIdPressed;
        }

        if (_statusIndicator is not null)
        {
            _statusIndicator.Pressed -= OnTrayIconPressed;
            _statusIndicator.Visible = false;
        }
    }

    public void UpdateState(bool isPetVisible, AutonomyMode mode, string statusSummary)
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

        var toggleIdx = _menu.GetItemIndex(ToggleVisibilityItemId);
        if (toggleIdx >= 0)
        {
            _menu.SetItemText(toggleIdx, isPetVisible ? "Hide Pet" : "Show Pet");
        }

        SetRadioChecked(AutonomyFreeItemId, mode == AutonomyMode.Free);
        SetRadioChecked(AutonomyQuietItemId, mode == AutonomyMode.Quiet);
        SetRadioChecked(AutonomyFocusItemId, mode == AutonomyMode.Focus);
    }

    private void SetRadioChecked(int itemId, bool isChecked)
    {
        if (_menu is null)
        {
            return;
        }

        var index = _menu.GetItemIndex(itemId);
        if (index >= 0)
        {
            _menu.SetItemChecked(index, isChecked);
        }
    }

    private void OnTrayIconPressed(long mouseButton, Vector2I mousePosition)
    {
        if ((MouseButton)mouseButton == MouseButton.Left)
        {
            ToggleVisibilityRequested?.Invoke();
        }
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
