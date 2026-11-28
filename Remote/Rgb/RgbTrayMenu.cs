using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Application = System.Windows.Application;

namespace LuminaControl.Remote.Rgb;

/// <summary>
/// Добавляет пункты управления RGB-подсветкой в общий трей LuminaControl.
/// </summary>
public static class RgbTrayMenu
{
    public static void AttachToMenu(ContextMenuStrip contextMenu, RgbController rgb, Action openEditor)
    {
        var foreColor = Color.FromArgb(0xF3, 0xF4, 0xF6);

        var openRgbItem = new ToolStripMenuItem("Редактор подсветки (RGB)") { ForeColor = foreColor };
        openRgbItem.Click += (_, _) => openEditor();

        var presetsMenu = new ToolStripMenuItem("Пресеты подсветки") { ForeColor = foreColor };
        if (presetsMenu.DropDown is ToolStripDropDownMenu dropDown)
        {
            dropDown.BackColor = Color.FromArgb(0x16, 0x18, 0x1C);
            dropDown.ForeColor = foreColor;
            dropDown.ShowImageMargin = false;
            dropDown.ShowCheckMargin = false;
            dropDown.Renderer = new DarkMenuRenderer();
        }

        var toggleRgbItem = new ToolStripMenuItem("Выключить подсветку") { ForeColor = foreColor };
        toggleRgbItem.Click += (_, _) => rgb.ToggleOffFromTrayOrPhone();

        var hwItem = new ToolStripMenuItem("Эффекты Fn + Пробел") { ForeColor = foreColor };
        hwItem.Click += (_, _) =>
        {
            try { rgb.SwitchToHardwareMode(); } catch { }
        };

        void SyncMenu(RgbStateDto state)
        {
            void ApplyUi()
            {
                bool isOff = state.EffectiveOff || state.Config.IsOff;
                toggleRgbItem.Text = state.AutoOffReason switch
                {
                    "external" => "Включить подсветку (внеш. экран)",
                    "monitors" => "Включить подсветку (экран выкл)",
                    _ => isOff ? "Включить подсветку" : "Выключить подсветку"
                };

                presetsMenu.DropDownItems.Clear();
                List<LightingPreset> presets = state.Config.Presets ?? [];
                foreach (LightingPreset preset in presets)
                {
                    string presetId = preset.Id;
                    bool isSelected = !isOff && string.Equals(preset.Id, state.Config.ActivePresetId, StringComparison.Ordinal);
                    string label = isSelected ? $"● {preset.Name}" : $"   {preset.Name}";
                    var item = new ToolStripMenuItem(label) { ForeColor = foreColor };
                    item.Click += (_, _) =>
                    {
                        try { rgb.SelectPresetById(presetId); } catch { }
                    };
                    presetsMenu.DropDownItems.Add(item);
                }
                presetsMenu.Enabled = presets.Count > 0;
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
                ApplyUi();
            else
                dispatcher.BeginInvoke((Action)ApplyUi);
        }

        rgb.StateChanged += SyncMenu;
        SyncMenu(rgb.GetStateSnapshot());

        contextMenu.Items.Add(new ToolStripSeparator());
        contextMenu.Items.Add(openRgbItem);
        contextMenu.Items.Add(presetsMenu);
        contextMenu.Items.Add(toggleRgbItem);
        contextMenu.Items.Add(hwItem);
    }
}
