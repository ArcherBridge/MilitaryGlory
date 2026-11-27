using System;
using System.Reflection;
using HarmonyLib;
using SandBox.View.Map;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace SpeedUp
{
    public sealed class SubModule : MBSubModuleBase
    {
        private Harmony _harmony;

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            _harmony = new Harmony("SpeedUp.TeleportAndGarrisonXp");
            _harmony.PatchAll(Assembly.GetExecutingAssembly());
        }

        protected override void OnSubModuleUnloaded()
        {
            _harmony?.UnpatchAll("SpeedUp.TeleportAndGarrisonXp");
            base.OnSubModuleUnloaded();
        }
    }

    [HarmonyPatch(typeof(MapScreen), "HandleLeftMouseButtonClick")]
    internal static class NativeMapTeleportPatch
    {
        private static bool Prefix(MapScreen __instance, CampaignVec2 __1)
        {
            if (!__instance.Input.IsControlDown()) return true;
            MobileParty mainParty = MobileParty.MainParty;
            if (mainParty == null) return true;

            // This is deliberately independent of Game.Current.CheatMode and
            // MapScreen.IsMapCheatsActive: only Ctrl + map click is enabled.
            mainParty.SetMoveModeHold();
            mainParty.Position = __1;
            return false;
        }
    }

    [HarmonyPatch(typeof(GarrisonRecruitmentCampaignBehavior), "HandleGarrisonXpChange")]
    internal static class GarrisonXpScopePatch
    {
        [ThreadStatic] internal static int Depth;

        private static void Prefix() => Depth++;

        private static Exception Finalizer(Exception __exception)
        {
            if (Depth > 0) Depth--;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(TroopRoster), nameof(TroopRoster.AddXpToTroop))]
    internal static class TripleGarrisonXpPatch
    {
        private static void Prefix(ref int xpAmount)
        {
            if (GarrisonXpScopePatch.Depth <= 0 || xpAmount <= 0) return;
            xpAmount = xpAmount > int.MaxValue / 3 ? int.MaxValue : xpAmount * 3;
        }
    }
}
