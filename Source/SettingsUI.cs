// PlumeFX - the quality setting in the game's settings menu (Esc -> Settings), below the stock entries, the way KSP
// Community Fixes adds its own. Optional: it needs Harmony (000_Harmony); without it PlumeFX runs as before and the level
// can be set in GameData/PlumeFX/PluginData/PlumeFX.cfg (quality = 1..4).
using System;
using HarmonyLib;
using KSP.Localization;
using UnityEngine;

namespace PlumeFX
{
    internal static class SettingsUI
    {
        static bool installed;
        static int pending = Quality.Default;

        public static void Install()
        {
            if (installed) return;
            installed = true;
            Harmony h = new Harmony("PlumeFX.SettingsUI");
            h.Patch(AccessTools.Method(typeof(GameplaySettingsScreen), "DrawMiniSettings"), null, new HarmonyMethod(typeof(SettingsUI), "DrawPostfix"));
            h.Patch(AccessTools.Method(typeof(GameplaySettingsScreen), "ApplySettings"), null, new HarmonyMethod(typeof(SettingsUI), "ApplyPostfix"));
            Cfg.Info("settings menu entry installed");
        }

        // the level's name, what it is for and what it costs (the game's language, Localization/PlumeFX.cfg)
        static string LevelText(int q)
        {
            q = Mathf.Clamp(q, Quality.Min, Quality.Max);
            return Localizer.Format("#PlumeFX_Q" + q) + "\n<color=#c8c8c8>" + Localizer.Format("#PlumeFX_Cost", Quality.CostPercent(q)) + "</color>";
        }

        static void DrawPostfix(ref DialogGUIBase[] __result)
        {
            pending = Mathf.Clamp(Cfg.quality, Quality.Min, Quality.Max);
            DialogGUISlider slider = new DialogGUISlider(delegate { return (float)pending; }, Quality.Min, Quality.Max, true, 200f, 20f,
                delegate (float v) { pending = Mathf.RoundToInt(v); });
            slider.tooltipText = Localizer.Format("#PlumeFX_QualityTip");
            DialogGUIBase[] add =
            {
                new DialogGUIBox(Localizer.Format("#PlumeFX_Settings"), -1f, 18f, null),
                new DialogGUIHorizontalLayout(TextAnchor.MiddleLeft, new DialogGUILabel(Localizer.Format("#PlumeFX_Quality"), 150f), slider, new DialogGUIFlexibleSpace()),
                // (as wide as the window's content, -1: with a fixed width the longest texts ran out on the right at the
                // game's UI scale; tall enough for three lines of description and the cost in every language)
                new DialogGUIHorizontalLayout(TextAnchor.UpperLeft, new DialogGUILabel(delegate { return LevelText(pending); }, -1f, 66f))
            };
            DialogGUIBase[] res = new DialogGUIBase[__result.Length + add.Length];
            Array.Copy(__result, res, __result.Length);
            Array.Copy(add, 0, res, __result.Length, add.Length);
            __result = res;
        }

        static void ApplyPostfix()
        {
            if (pending == Cfg.quality) return;
            Cfg.quality = pending;
            Quality.Apply();
            Cfg.SaveUser();
            Cfg.Info("quality level " + Cfg.quality + " (resolution " + Quality.resolution.ToString("0.##") + ", steps " + Quality.steps + ")");
        }
    }

    // loads the settings once at the main menu and adds the menu entry (needs Harmony: without it only the log line)
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class PlumeFXSettingsLoader : MonoBehaviour
    {
        void Start()
        {
            Cfg.Load();
            try { InstallUI(); }
            catch (Exception e) { Cfg.Info("no entry in the settings menu (Harmony missing?): " + e.GetType().Name + " " + e.Message); }
        }

        // separate method: if Harmony is missing, only compiling this one fails (caught above)
        static void InstallUI() { SettingsUI.Install(); }
    }
}
