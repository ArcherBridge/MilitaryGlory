using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Bannerlord.UIExtenderEx.Attributes;
using Bannerlord.UIExtenderEx.Prefabs2;
using Bannerlord.UIExtenderEx.ViewModels;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.CampaignSystem.ViewModelCollection.Party;
using TaleWorlds.CampaignSystem.ViewModelCollection.Conversation;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.Core;
using TaleWorlds.Core.ViewModelCollection;
using TaleWorlds.Core.ViewModelCollection.Information;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;

namespace MilitaryGlory
{
    public sealed class SoldierLedgerRowVM : ViewModel
    {
        public SoldierLedgerRowVM(SoldierRecord record)
        {
            CharacterObject troop = MBObjectManager.Instance?.GetObject<CharacterObject>(record.CharacterId);
            Number = record.Number.ToString();
            TroopName = troop?.Name?.ToString() ?? record.TroopName ?? record.CharacterId ?? "";
            Defeats = record.Defeats.ToString();
            Wounds = record.Wounds.ToString();
            Origin = string.IsNullOrEmpty(record.OriginText)
                ? MGText.Get("MG_ORIGIN_UNKNOWN", "Unknown origin") : record.OriginText;
            Status = GetStatus(record);
        }

        private static string GetStatus(SoldierRecord record)
        {
            if (MilitaryGloryBehavior.Instance?.IsRecordInMainParty(record) == true)
                return MGText.Get("MG_LEDGER_IN_PARTY", "In party");
            if (record.IsActive)
                return !string.IsNullOrEmpty(record.PendingDestinationText)
                    ? record.PendingDestinationText
                    : MGText.Get("MG_STATUS_TRANSFERRED", "Transferred / dismissed");
            if (!string.IsNullOrEmpty(record.InactiveStatusText)) return record.InactiveStatusText;
            if (record.InactiveStatus == "dead") return MGText.Get("MG_LEDGER_DEAD", "Killed in action");
            if (record.InactiveStatus == "promoted") return MGText.Get("MG_LEDGER_PROMOTED", "Ennobled");
            return MGText.Get("MG_STATUS_TRANSFERRED", "Transferred / dismissed");
        }

        [DataSourceProperty] public string Number { get; }
        [DataSourceProperty] public string TroopName { get; }
        [DataSourceProperty] public string Defeats { get; }
        [DataSourceProperty] public string Wounds { get; }
        [DataSourceProperty] public string Origin { get; }
        [DataSourceProperty] public string Status { get; }
    }

    public sealed class SoldierRowVM : ViewModel
    {
        private readonly SoldierRecord _record;
        private readonly Action<SoldierRecord, bool> _move;
        private readonly string _troopName;
        public HintViewModel TalkHint { get; }
        public SoldierRowVM(SoldierRecord record, CharacterObject currentTroop, bool inMainParty,
            Action<SoldierRecord, bool> move)
        {
            _record = record;
            _troopName = currentTroop?.Name?.ToString() ?? "";
            IsInMainParty = inMainParty;
            _move = move;
            TalkHint = new HintViewModel(new TextObject(MGText.Get("MG_UI_TALK", "Talk")), null);
        }
        [DataSourceProperty] public string TroopName => _troopName;
        [DataSourceProperty] public string Number => _record.Number.ToString();
        [DataSourceProperty] public string Defeats => _record.Defeats.ToString();
        [DataSourceProperty] public string Wounds => _record.Wounds.ToString();
        [DataSourceProperty] public string Status => _record.IsWounded ?
            MGText.Get("MG_STATUS_WOUNDED", "Wounded") : MGText.Get("MG_STATUS_READY", "Ready");
        [DataSourceProperty] public bool IsInMainParty { get; }
        [DataSourceProperty] public bool IsOutsideMainParty => !IsInMainParty;
        [DataSourceProperty] public bool CanTalk => true;
        [DataSourceProperty] public string TalkText => MGText.Get("MG_UI_TALK", "Talk");
        [DataSourceMethod] public void ExecuteMoveLeft() => _move?.Invoke(_record, true);
        [DataSourceMethod] public void ExecuteMoveRight() => _move?.Invoke(_record, false);
        [DataSourceMethod] public void ExecuteTalk() => PartyVMMixin.TalkToVeteran(_record);
    }

    [ViewModelMixin]
    public sealed class PartyVMMixin : BaseViewModelMixin<PartyVM>
    {
        private bool _isOpen;
        private bool _ledgerIsOpen;
        private string _selectedName = "";
        private PartyCharacterVM _selectedTroop;
        private PartyBase _sourceParty;
        private PartyBase _otherParty;
        private readonly Dictionary<string, int> _initialLeftRoster = new Dictionary<string, int>();
        private readonly Dictionary<string, int> _initialRightRoster = new Dictionary<string, int>();
        private readonly Dictionary<string, int> _loggedLeftDepartures = new Dictionary<string, int>();
        private readonly Dictionary<string, int> _loggedRightDepartures = new Dictionary<string, int>();
        private static PartyVMMixin _active;
        internal static bool IsPartyScreenActive => _active != null;
        private MBBindingList<SoldierRowVM> _soldiers = new MBBindingList<SoldierRowVM>();
        private MBBindingList<SoldierLedgerRowVM> _ledger = new MBBindingList<SoldierLedgerRowVM>();
        private readonly HintViewModel _ledgerHint;
        public PartyVMMixin(PartyVM vm) : base(vm)
        {
            _ledgerHint = new HintViewModel(new TextObject(MGText.Get("MG_UI_LEDGER", "Roster")), null);
            _active = this;
            if (vm.PartyScreenLogic != null)
            {
                _initialLeftRoster = Snapshot(vm.PartyScreenLogic.LeftOwnerParty?.MemberRoster);
                _initialRightRoster = Snapshot(vm.PartyScreenLogic.RightOwnerParty?.MemberRoster);
                vm.PartyScreenLogic.PartyScreenClosedEvent += OnPartyScreenClosed;
            }
        }

        private static Dictionary<string, int> Snapshot(TroopRoster roster) => roster?.GetTroopRoster()
            .Where(x => x.Character != null && !x.Character.IsHero && x.Number > 0)
            .GroupBy(x => x.Character.StringId).ToDictionary(x => x.Key, x => x.Sum(y => y.Number))
            ?? new Dictionary<string, int>();

        public override void OnFinalize()
        {
            if (ViewModel?.PartyScreenLogic != null) ViewModel.PartyScreenLogic.PartyScreenClosedEvent -= OnPartyScreenClosed;
            if (_active == this) _active = null;
            base.OnFinalize();
        }

        private void OnPartyScreenClosed(PartyBase leftOwnerParty, TroopRoster leftMemberRoster,
            TroopRoster leftPrisonRoster, PartyBase rightOwnerParty, TroopRoster rightMemberRoster,
            TroopRoster rightPrisonRoster, bool fromCancel)
        {
            if (!fromCancel)
            {
                MilitaryGloryBehavior.Instance?.AuthorizePartyScreenAdditions(leftOwnerParty,
                    leftMemberRoster, _initialLeftRoster, _loggedLeftDepartures,
                    rightOwnerParty, rightMemberRoster, _initialRightRoster,
                    _loggedRightDepartures);
                MilitaryGloryBehavior.Instance?.ApplyConfirmedPartyScreenDepartures(
                    leftOwnerParty, leftMemberRoster, _initialLeftRoster,
                    _loggedLeftDepartures, rightOwnerParty, rightMemberRoster,
                    _initialRightRoster, _loggedRightDepartures);
            }
            MilitaryGloryBehavior.Instance?.FinishPartyScreenTransaction(fromCancel);
        }

        internal static void LogNativeTransfer(PartyVM partyVm, PartyCharacterVM troop,
            int transferAmount, object fromSide)
        {
            var active = _active;
            if (active == null || active.ViewModel != partyVm || troop?.Character == null ||
                transferAmount <= 0 || fromSide == null) return;
            Dictionary<string, int> journal;
            string side = fromSide.ToString();
            if (side == "Left") journal = active._loggedLeftDepartures;
            else if (side == "Right") journal = active._loggedRightDepartures;
            else return;
            string characterId = troop.Character.StringId;
            journal[characterId] = journal.TryGetValue(characterId, out int existing)
                ? existing + transferAmount : transferAmount;
        }

        internal static void TalkToVeteran(SoldierRecord record)
        {
            var active = _active;
            if (active?._selectedTroop?.Character == null) return;
            try
            {
                CharacterObject troop = active._selectedTroop.Character;
                PartyBase party = active._sourceParty;
                if (party == null) return;
                if (active.ViewModel == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage(MGText.Get("MG_PARTY_BLOCKED", "Resolve the pending party-screen operation first.")));
                    return;
                }
                active.MilitaryGloryIsOpen = false;
                // Use the exact native wanderer flow. The custom roster is only an extra
                // overlay: close it, register our dossier, then let PartyVM.ExecuteTalk
                // handle staged changes and open CampaignMission's conversation directly.
                MilitaryGloryBehavior.Instance?.StartVeteranConversation(record, troop, party);
                active.ViewModel.ExecuteTalk();
            }
            catch (Exception ex)
            {
                MilitaryGloryBehavior.Instance?.CancelPendingConversation();
                InformationManager.DisplayMessage(new InformationMessage(
                    MGText.Get("MG_CONVERSATION_FAILED", "Military Glory: conversation could not be opened (") +
                    ex.GetBaseException().Message + ")"));
            }
        }

        [DataSourceProperty] public bool MilitaryGloryIsOpen { get => _isOpen; set { if (_isOpen != value) { _isOpen = value; OnPropertyChangedWithValue(value); } } }
        [DataSourceProperty] public string MilitaryGlorySelectedName { get => _selectedName; set { if (_selectedName != value) { _selectedName = value; OnPropertyChangedWithValue(value); } } }
        [DataSourceProperty] public MBBindingList<SoldierRowVM> MilitaryGlorySoldiers => _soldiers;
        [DataSourceProperty] public bool MilitaryGloryLedgerIsOpen { get => _ledgerIsOpen; set { if (_ledgerIsOpen != value) { _ledgerIsOpen = value; OnPropertyChangedWithValue(value); } } }
        [DataSourceProperty] public MBBindingList<SoldierLedgerRowVM> MilitaryGloryLedger => _ledger;
        [DataSourceProperty] public HintViewModel MilitaryGloryLedgerHint => _ledgerHint;
        [DataSourceProperty] public string MilitaryGloryLedgerTitle => MGText.Get("MG_UI_LEDGER_TITLE", "Complete Soldier Roster");
        [DataSourceProperty] public string MilitaryGloryHeaderOrigin => MGText.Get("MG_UI_ORIGIN", "Recruitment origin");
        [DataSourceProperty] public string MilitaryGloryHeaderName => MGText.Get("MG_UI_NAME", "Troop");
        [DataSourceProperty] public string MilitaryGloryHeaderNumber => MGText.Get("MG_UI_NUMBER", "Number");
        [DataSourceProperty] public string MilitaryGloryHeaderKills => MGText.Get("MG_UI_KILLS", "Defeats");
        [DataSourceProperty] public string MilitaryGloryHeaderWounds => MGText.Get("MG_UI_WOUNDS", "Times Wounded");
        [DataSourceProperty] public string MilitaryGloryHeaderStatus => MGText.Get("MG_UI_STATUS", "Status");
        [DataSourceProperty] public string MilitaryGloryHeaderAction => MGText.Get("MG_UI_ACTION", "Action");

        [DataSourceMethod]
        public void ExecuteOpenMilitaryGlory()
        {
            OpenFor(ViewModel.CurrentCharacter);
        }

        internal static void OpenFor(PartyCharacterVM selectedTroop)
        {
            _active?.OpenForInternal(selectedTroop);
        }

        private void OpenForInternal(PartyCharacterVM selectedTroop)
        {
            _selectedTroop = selectedTroop;
            var character = _selectedTroop?.Character;
            // Prisoner stacks are not members of either party.  Looking them up by
            // character and owner party can otherwise display dossiers belonging to
            // enlisted troops of the same type, making an unrecruited captive appear
            // to have received a permanent number.
            if (character == null || character.IsHero || _selectedTroop.IsPrisoner) return;
            bool fromMain = ViewModel.MainPartyTroops.Contains(_selectedTroop);
            _sourceParty = fromMain ? MobileParty.MainParty?.Party : GetOtherParty();
            _otherParty = fromMain ? GetOtherParty() : MobileParty.MainParty?.Party;
            if (!MilitaryGloryBehavior.IsTrackedParty(_sourceParty)) return;
            MilitaryGloryBehavior.Instance?.SynchronizeAll();
            MilitaryGlorySelectedName = character.Name.ToString();
            RebuildRows();
            MilitaryGloryIsOpen = true;
        }

        private PartyBase GetOtherParty()
        {
            var logic = ViewModel.PartyScreenLogic;
            if (logic == null) return null;
            return logic.LeftOwnerParty != MobileParty.MainParty?.Party ? logic.LeftOwnerParty : logic.RightOwnerParty;
        }

        private void RebuildRows()
        {
            _soldiers.Clear();
            IEnumerable<SoldierRecord> records = MilitaryGloryBehavior.Instance?.GetRecords(_selectedTroop?.Character, _sourceParty, false)
                ?? Enumerable.Empty<SoldierRecord>();
            CharacterObject currentTroop = _selectedTroop?.Character;
            foreach (var record in records)
                _soldiers.Add(new SoldierRowVM(record, currentTroop, true, MoveSoldier));
        }

        private void MoveSoldier(SoldierRecord record, bool toMain)
        {
            PartyBase destination = toMain ? MobileParty.MainParty?.Party : _otherParty;
            // A null destination is the normal left-hand side of the ordinary party screen:
            // moving a main-party soldier there means dismissing that soldier.
            if (record == null || destination == _sourceParty ||
                ViewModel == null || _selectedTroop == null) return;
            try
            {
                // Native PartyScreen uses Right for the player's list and Left for the other party list.
                Type sideType = typeof(PartyScreenLogic).GetNestedType("PartyRosterSide",
                    BindingFlags.Public | BindingFlags.NonPublic);
                if (sideType == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage(MGText.Get("MG_TRANSFER_UNSUPPORTED", "Military Glory: this game version does not support individual transfers.")));
                    return;
                }
                object fromSide = Enum.Parse(sideType,
                    _sourceParty == MobileParty.MainParty?.Party ? "Right" : "Left");
                // Let native code validate and perform the transfer, then correct only the
                // healthy/wounded split in its temporary rosters according to the selected
                // virtual dossier. This avoids depending on native's global transfer-priority
                // switch and preserves all normal capacity, cost and confirm/cancel handling.
                MethodInfo getRoster = typeof(PartyScreenLogic).GetMethod("GetRoster",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var rosterParameters = getRoster?.GetParameters();
                if (rosterParameters == null || rosterParameters.Length != 2 ||
                    !rosterParameters[0].ParameterType.IsEnum || !rosterParameters[1].ParameterType.IsEnum)
                {
                    InformationManager.DisplayMessage(new InformationMessage(MGText.Get("MG_TRANSFER_UNSUPPORTED", "Military Glory: this game version does not support individual transfers.")));
                    return;
                }
                object toSide = Enum.Parse(sideType,
                    _sourceParty == MobileParty.MainParty?.Party ? "Left" : "Right");
                object memberType = Enum.Parse(rosterParameters[1].ParameterType, "Member");
                var sourceRoster = getRoster.Invoke(ViewModel.PartyScreenLogic,
                    new[] { fromSide, memberType }) as TroopRoster;
                var destinationRoster = getRoster.Invoke(ViewModel.PartyScreenLogic,
                    new[] { toSide, memberType }) as TroopRoster;
                if (sourceRoster == null || destinationRoster == null)
                {
                    InformationManager.DisplayMessage(new InformationMessage(MGText.Get("MG_TRANSFER_UNSUPPORTED", "Military Glory: this game version does not support individual transfers.")));
                    return;
                }

                CharacterObject character = _selectedTroop.Character;
                int sourceWoundedBefore = sourceRoster.GetTroopRoster()
                    .Where(x => x.Character == character).Sum(x => x.WoundedNumber);
                int destinationWoundedBefore = destinationRoster.GetTroopRoster()
                    .Where(x => x.Character == character).Sum(x => x.WoundedNumber);
                int sourceCountBefore = sourceRoster.GetTroopCount(character);

                // Use the same public command as the native single-transfer button.  The row VM
                // owns its real side and insertion index; calling PartyVM.OnTransferTroop with a
                // fabricated index bypasses that state and is ignored in several party screens.
                _selectedTroop.ExecuteTransferSingle();

                int sourceCountAfter = sourceRoster.GetTroopCount(character);
                if (sourceCountAfter != sourceCountBefore - 1)
                    return;

                int desiredSourceWounded = sourceWoundedBefore - (record.IsWounded ? 1 : 0);
                int desiredDestinationWounded = destinationWoundedBefore + (record.IsWounded ? 1 : 0);
                int sourceWoundedAfter = sourceRoster.GetTroopRoster()
                    .Where(x => x.Character == character).Sum(x => x.WoundedNumber);
                int destinationWoundedAfter = destinationRoster.GetTroopRoster()
                    .Where(x => x.Character == character).Sum(x => x.WoundedNumber);
                if (sourceWoundedAfter != desiredSourceWounded)
                    sourceRoster.AddToCounts(character, 0, false, desiredSourceWounded - sourceWoundedAfter);
                if (destinationWoundedAfter != desiredDestinationWounded)
                    destinationRoster.AddToCounts(character, 0, false,
                        desiredDestinationWounded - destinationWoundedAfter);
            }
            catch (Exception ex)
            {
                InformationManager.DisplayMessage(new InformationMessage(MGText.Get("MG_TRANSFER_FAILED", "Military Glory: transfer failed (") + ex.GetBaseException().Message + ")"));
                return;
            }
            MilitaryGloryBehavior.Instance?.MarkPendingTransfer(record, destination);
            RebuildRows();
            ViewModel.RefreshValues();
        }

        [DataSourceMethod] public void ExecuteCloseMilitaryGlory() => MilitaryGloryIsOpen = false;
        [DataSourceMethod]
        public void ExecuteOpenMilitaryGloryLedger()
        {
            MilitaryGloryIsOpen = false;
            ShowCompleteLedger();
        }

        internal static void ShowCompleteLedger()
        {
            var records = (MilitaryGloryBehavior.Instance?.GetAllRecords() ??
                Array.Empty<SoldierRecord>()).ToList();
            var elements = records.Select(record =>
            {
                var row = new SoldierLedgerRowVM(record);
                string text = "#" + row.Number + "  " + row.TroopName + "  |  " +
                              MGText.Get("MG_UI_KILLS", "Defeats") + ": " + row.Defeats + "  |  " +
                              MGText.Get("MG_UI_WOUNDS", "Wounds") + ": " + row.Wounds + "  |  " +
                              row.Origin + "  |  " + row.Status;
                return new InquiryElement(record, text, null, true, text);
            }).ToList();
            string description = records.Count == 0
                ? MGText.Get("MG_UI_LEDGER_EMPTY", "No soldier records.")
                : MGText.Get("MG_UI_LEDGER_SCROLL_HINT", "Scroll to view the complete roster.");
            MBInformationManager.ShowMultiSelectionInquiry(new MultiSelectionInquiryData(
                MGText.Get("MG_UI_LEDGER_TITLE", "Complete Soldier Roster"), description,
                elements, false, 0, 1, MGText.Get("MG_CLOSE", "Close"), "",
                _ => { }, null, "", false), true, false);
        }
        [DataSourceMethod] public void ExecuteCloseMilitaryGloryLedger() => MilitaryGloryLedgerIsOpen = false;
    }

    [HarmonyPatch(typeof(PartyVM), "OnTransferTroop")]
    internal static class PartyTransferJournalPatch
    {
        private static void Postfix(PartyVM __instance, object[] __args)
        {
            if (__args == null || __args.Length != 4) return;
            PartyVMMixin.LogNativeTransfer(__instance, __args[0] as PartyCharacterVM,
                __args[2] is int amount ? amount : 0, __args[3]);
        }
    }

    [ViewModelMixin]
    public sealed class PartyCharacterMilitaryGloryMixin : BaseViewModelMixin<PartyCharacterVM>
    {
        public PartyCharacterMilitaryGloryMixin(PartyCharacterVM vm) : base(vm)
        {
            MilitaryGloryRosterHint = new HintViewModel(
                new TextObject(MGText.Get("MG_UI_ROSTER_HINT", "Military Glory Roster")), null);
        }
        [DataSourceProperty] public HintViewModel MilitaryGloryRosterHint { get; }
        [DataSourceProperty] public bool MilitaryGloryCanInspect => ViewModel?.Character != null &&
            !ViewModel.Character.IsHero && !ViewModel.IsPrisoner;
        [DataSourceMethod] public void ExecuteOpenMilitaryGloryRoster() => PartyVMMixin.OpenFor(ViewModel);
    }

    [PrefabExtension("PartyTroopTuple", "descendant::ScrollablePanel[@Id='UpgradesPanel']")]
    public sealed class PartyTroopTupleMilitaryGloryPatch : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;
        internal const string ButtonXml = @"
<ButtonWidget Id='MilitaryGloryInspectButton' WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='64' SuggestedHeight='50' MarginLeft='10' MarginRight='10' VerticalAlignment='Center' Brush='Party.TalkSlot.Background' IsVisible='@MilitaryGloryCanInspect' DoNotPassEventsToChildren='true' UpdateChildrenStates='true' Command.Click='ExecuteOpenMilitaryGloryRoster'><Children><Widget DoNotAcceptEvents='true' WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='42' SuggestedHeight='42' HorizontalAlignment='Center' VerticalAlignment='Center' Sprite='PartyScreen\talk_icon' HueFactor='10' SaturationFactor='60' ValueFactor='20'/><HintWidget DataSource='{MilitaryGloryRosterHint}' WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' Command.HoverBegin='ExecuteBeginHint' Command.HoverEnd='ExecuteEndHint'/></Children></ButtonWidget>";
        [PrefabExtensionText]
        public string Xml => ButtonXml;
    }

    [PrefabExtension("PartyTroopTupleLeft", "descendant::BrushWidget[@Id='Main']/Children")]
    public sealed class PartyTroopTupleLeftMilitaryGloryPatch : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;
        [PrefabExtensionText]
        public string Xml => @"
<ButtonWidget Id='MilitaryGloryInspectButtonLeft' WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='44' SuggestedHeight='44' MarginRight='130' HorizontalAlignment='Right' VerticalAlignment='Center' Brush='Party.TalkSlot.Background' IsVisible='@MilitaryGloryCanInspect' DoNotPassEventsToChildren='true' UpdateChildrenStates='true' Command.Click='ExecuteOpenMilitaryGloryRoster'><Children><Widget DoNotAcceptEvents='true' WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='34' SuggestedHeight='34' HorizontalAlignment='Center' VerticalAlignment='Center' Sprite='PartyScreen\talk_icon' HueFactor='10' SaturationFactor='60' ValueFactor='20'/><HintWidget DataSource='{MilitaryGloryRosterHint}' WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' Command.HoverBegin='ExecuteBeginHint' Command.HoverEnd='ExecuteEndHint'/></Children></ButtonWidget>";
    }

    [ViewModelMixin]
    public sealed class ConversationMilitaryGloryMixin : BaseViewModelMixin<MissionConversationVM>
    {
        public ConversationMilitaryGloryMixin(MissionConversationVM vm) : base(vm) { }
        [DataSourceProperty] public string MilitaryGloryConversationNumber =>
            MilitaryGloryBehavior.Instance?.ConversationNumberText ?? "";
        [DataSourceProperty] public bool MilitaryGloryConversationHasNumber =>
            !string.IsNullOrEmpty(MilitaryGloryConversationNumber);
    }

    public sealed class ClanSoldierRowVM : ViewModel
    {
        private readonly ClanMilitaryGloryMixin _owner;
        internal readonly SoldierRecord Record;
        private bool _isSelected;
        public ClanSoldierRowVM(ClanMilitaryGloryMixin owner, SoldierRecord record)
        {
            _owner = owner;
            Record = record;
            CharacterObject troop = MBObjectManager.Instance?.GetObject<CharacterObject>(record.CharacterId);
            Number = record.Number.ToString();
            TroopName = troop?.Name?.ToString() ?? record.TroopName ?? record.CharacterId ?? "";
        }
        [DataSourceProperty] public string Number { get; }
        [DataSourceProperty] public string TroopName { get; }
        [DataSourceProperty] public bool IsSelected { get => _isSelected; internal set { if (_isSelected != value) { _isSelected = value; OnPropertyChangedWithValue(value); } } }
        [DataSourceMethod] public void ExecuteSelect() => _owner.Select(this);
    }

    [ViewModelMixin]
    public sealed class ClanMilitaryGloryMixin : BaseViewModelMixin<ClanManagementVM>
    {
        private bool _isSelected;
        private ClanSoldierRowVM _selected;
        public static ClanMilitaryGloryMixin Active { get; private set; }
        public ClanMilitaryGloryMixin(ClanManagementVM vm) : base(vm) => Active = this;

        [DataSourceProperty] public bool MilitaryGloryIsSelected { get => _isSelected; private set { if (_isSelected != value) { _isSelected = value; OnPropertyChangedWithValue(value); } } }
        [DataSourceProperty] public string MilitaryGloryTabText => MGText.Get("MG_UI_GUARDS", "Imperial Guard");
        [DataSourceProperty] public string MilitaryGloryHeaderNumber => MGText.Get("MG_UI_NUMBER", "Number");
        [DataSourceProperty] public string MilitaryGloryHeaderName => MGText.Get("MG_UI_NAME", "Troop");
        [DataSourceProperty] public MBBindingList<ClanSoldierRowVM> MilitaryGlorySoldiers { get; } = new MBBindingList<ClanSoldierRowVM>();
        [DataSourceProperty] public bool MilitaryGloryHasSelection => _selected != null;
        [DataSourceProperty] public string MilitaryGlorySelectedName => _selected?.TroopName ?? "";
        [DataSourceProperty] public string MilitaryGloryKills => MGText.Get("MG_UI_KILLS_SHORT", "Kills") + ": " + (_selected?.Record.Defeats ?? 0);
        [DataSourceProperty] public string MilitaryGloryWounds => MGText.Get("MG_UI_WOUNDS_SHORT", "Wounds") + ": " + (_selected?.Record.Wounds ?? 0);
        [DataSourceProperty] public string MilitaryGloryMerit => MGText.Get("MG_UI_MERIT_SHORT", "Merit") + ": " + (_selected?.Record.Merit ?? 0);
        [DataSourceProperty] public string MilitaryGloryOrigin => MGText.Get("MG_UI_SOURCE", "Source") + ": " + (_selected?.Record.OriginText ?? MGText.Get("MG_ORIGIN_UNKNOWN", "Unknown origin"));
        [DataSourceProperty] public string MilitaryGloryStatus => MGText.Get("MG_UI_STATE", "Status") + ": " + (_selected == null ? "" : new SoldierLedgerRowVM(_selected.Record).Status);
        [DataSourceProperty] public string MilitaryGloryJoined => MGText.Get("MG_UI_JOIN_DATE", "Joined") + ": " +
            (_selected == null ? "" : FormatCampaignDate(_selected.Record.JoinedYear, _selected.Record.JoinedSeason, _selected.Record.JoinedDay));
        [DataSourceProperty] public string MilitaryGloryLeft => MGText.Get("MG_UI_LEAVE_DATE", "Left") + ": " +
            (_selected == null ? "" : FormatCampaignDate(_selected.Record.LeftYear, _selected.Record.LeftSeason, _selected.Record.LeftDay));
        [DataSourceProperty] public CharacterViewModel MilitaryGloryCharacterModel { get; private set; } = new CharacterViewModel();

        private static string FormatCampaignDate(int year, int season, int day)
        {
            if (year <= 0 || day <= 0) return "--";
            string seasonText;
            switch (season)
            {
                case 0: seasonText = MGText.Get("MG_SEASON_SPRING", "Spring "); break;
                case 1: seasonText = MGText.Get("MG_SEASON_SUMMER", "Summer "); break;
                case 2: seasonText = MGText.Get("MG_SEASON_AUTUMN", "Autumn "); break;
                case 3: seasonText = MGText.Get("MG_SEASON_WINTER", "Winter "); break;
                default: return "--";
            }
            return year + MGText.Get("MG_DATE_YEAR_SUFFIX", " ") + seasonText + day +
                   MGText.Get("MG_DATE_DAY_SUFFIX", "");
        }

        [DataSourceMethod]
        public void ExecuteSelectMilitaryGlory()
        {
            ViewModel.IsMembersSelected = ViewModel.IsPartiesSelected = ViewModel.IsFiefsSelected = ViewModel.IsIncomeSelected = false;
            ViewModel.ClanMembers.IsSelected = false;
            ViewModel.ClanParties.IsSelected = false;
            ViewModel.ClanFiefs.IsSelected = false;
            ViewModel.ClanIncome.IsSelected = false;
            MilitaryGlorySoldiers.Clear();
            foreach (SoldierRecord record in MilitaryGloryBehavior.Instance?.GetAllRecords() ?? Array.Empty<SoldierRecord>())
                MilitaryGlorySoldiers.Add(new ClanSoldierRowVM(this, record));
            Select(MilitaryGlorySoldiers.FirstOrDefault());
            MilitaryGloryIsSelected = true;
        }

        internal void Select(ClanSoldierRowVM row)
        {
            if (_selected != null) _selected.IsSelected = false;
            _selected = row;
            if (_selected != null) _selected.IsSelected = true;
            CharacterObject troop = _selected == null ? null : MBObjectManager.Instance?.GetObject<CharacterObject>(_selected.Record.CharacterId);
            CharacterViewModel characterModel = new CharacterViewModel((CharacterViewModel.StanceTypes)0);
            if (troop != null)
            {
                characterModel.FillFrom(troop, -1, Clan.PlayerClan?.Banner?.BannerCode);
                characterModel.ArmorColor1 = Clan.PlayerClan?.Color ?? 0;
                characterModel.ArmorColor2 = Clan.PlayerClan?.Color2 ?? 0;
            }
            MilitaryGloryCharacterModel = characterModel;
            OnPropertyChanged(nameof(MilitaryGloryCharacterModel));
            OnPropertyChanged(nameof(MilitaryGloryHasSelection));
            OnPropertyChanged(nameof(MilitaryGlorySelectedName));
            OnPropertyChanged(nameof(MilitaryGloryKills));
            OnPropertyChanged(nameof(MilitaryGloryWounds));
            OnPropertyChanged(nameof(MilitaryGloryMerit));
            OnPropertyChanged(nameof(MilitaryGloryOrigin));
            OnPropertyChanged(nameof(MilitaryGloryStatus));
            OnPropertyChanged(nameof(MilitaryGloryJoined));
            OnPropertyChanged(nameof(MilitaryGloryLeft));
        }

        internal void Deselect(ClanManagementVM vm)
        {
            if (ReferenceEquals(ViewModel, vm)) MilitaryGloryIsSelected = false;
        }
    }

    [HarmonyPatch(typeof(ClanManagementVM), "SetSelectedCategory")]
    internal static class ClanMilitaryGlorySelectionPatch
    {
        private static void Postfix(ClanManagementVM __instance) => ClanMilitaryGloryMixin.Active?.Deselect(__instance);
    }

    [PrefabExtension("ClanScreen", "descendant::ButtonWidget[@CommandParameter.Click='2']")]
    public sealed class ClanMilitaryGloryTabPatch : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Prepend;
        [PrefabExtensionText]
        public string Xml => @"
<ButtonWidget DoNotPassEventsToChildren='true' WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='!Header.Tab.Center.Width.Scaled' SuggestedHeight='!Header.Tab.Center.Height.Scaled' PositionYOffset='6' Brush='Header.Tab.Center' Command.Click='ExecuteSelectMilitaryGlory' IsSelected='@MilitaryGloryIsSelected' UpdateChildrenStates='true'><Children><TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' Brush='Clan.TabControl.Text' Text='@MilitaryGloryTabText'/></Children></ButtonWidget>";
    }

    [PrefabExtension("ClanScreen", "descendant::ClanFiefs")]
    public sealed class ClanMilitaryGloryPagePatch : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Prepend;

        [PrefabExtensionText]
        public string Xml => @"
<Widget Id='MilitaryGloryClanPage' WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' IsVisible='@MilitaryGloryIsSelected' DoNotAcceptEvents='true'><Children>
  <BrushListPanel WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='620' MarginTop='6' MarginBottom='9' MarginLeft='17' Brush='Frame1Brush' StackLayout.LayoutMethod='VerticalTopToBottom'><Children>
    <ListPanel WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='50'><Children><TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='130' Brush='Clan.LeftPanel.Header.Text' Text='@MilitaryGloryHeaderNumber'/><TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' Brush='Clan.LeftPanel.Header.Text' Text='@MilitaryGloryHeaderName'/></Children></ListPanel>
    <Widget WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' MarginLeft='3' MarginRight='2' MarginBottom='3'><Children>
      <ScrollablePanel WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' MarginRight='15' AutoHideScrollBars='true' ClipRect='MilitaryGloryClanClip' InnerPanel='MilitaryGloryClanClip\MilitaryGloryClanList' MouseScrollAxis='Vertical' OnlyAcceptScrollEventIfCanScroll='true' VerticalScrollbar='..\MilitaryGloryClanScrollbar\Scrollbar'><Children><Widget Id='MilitaryGloryClanClip' WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' ClipContents='true'><Children><ListPanel Id='MilitaryGloryClanList' DataSource='{MilitaryGlorySoldiers}' WidthSizePolicy='StretchToParent' HeightSizePolicy='CoverChildren' StackLayout.LayoutMethod='VerticalTopToBottom'><ItemTemplate><ButtonWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='55' Brush='Clan.Item.Tuple' Command.Click='ExecuteSelect' IsSelected='@IsSelected' DoNotPassEventsToChildren='true' UpdateChildrenStates='true'><Children><TextWidget DoNotAcceptEvents='true' WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='120' MarginLeft='10' Brush='Clan.Tuple.Name.Text' Text='@Number'/><TextWidget DoNotAcceptEvents='true' WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' MarginLeft='135' Brush='Clan.Tuple.Name.Text' Text='@TroopName'/></Children></ButtonWidget></ItemTemplate></ListPanel></Children></Widget></Children></ScrollablePanel>
      <Standard.VerticalScrollbar Id='MilitaryGloryClanScrollbar' HeightSizePolicy='StretchToParent' HorizontalAlignment='Right' VerticalAlignment='Bottom' MarginRight='2' MarginLeft='2'/>
    </Children></Widget>
  </Children></BrushListPanel>
  <Widget WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' MarginLeft='650' MarginRight='30' IsVisible='@MilitaryGloryHasSelection'><Children>
    <Widget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='465'><Children>
      <CharacterTableauWidget DataSource='{MilitaryGloryCharacterModel}' WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='600' SuggestedHeight='1000' VerticalAlignment='Bottom' PositionXOffset='-125' PositionYOffset='100' BannerCodeText='@BannerCodeText' BodyProperties='@BodyProperties' CharStringId='@CharStringId' ClipContents='false' EquipmentCode='@EquipmentCode' IsFemale='@IsFemale' MountCreationKey='@MountCreationKey' StanceIndex='@StanceIndex' ArmorColor1='@ArmorColor1' ArmorColor2='@ArmorColor2' Race='@Race'/>
      <Widget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='123' VerticalAlignment='Bottom' PositionYOffset='20' Sprite='Clan\clan_portrait_shadow' IsEnabled='false'/>
    </Children></Widget>
    <ListPanel WidthSizePolicy='StretchToParent' HeightSizePolicy='CoverChildren' MarginLeft='440' MarginRight='35' MarginTop='75' StackLayout.LayoutMethod='VerticalTopToBottom'><Children><TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='70' MarginBottom='25' Brush='Clan.RightPanel.Name.Text' Text='@MilitaryGlorySelectedName'/><TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='45' Brush='Clan.Subtitle.Text' Text='@MilitaryGloryKills'/><TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='45' Brush='Clan.Subtitle.Text' Text='@MilitaryGloryWounds'/><TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='45' Brush='Clan.Subtitle.Text' Text='@MilitaryGloryMerit'/><TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='45' Brush='Clan.Subtitle.Text' Text='@MilitaryGloryOrigin'/><TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='45' Brush='Clan.Subtitle.Text' Text='@MilitaryGloryStatus'/><TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='45' Brush='Clan.Subtitle.Text' Text='@MilitaryGloryJoined'/><TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='45' Brush='Clan.Subtitle.Text' Text='@MilitaryGloryLeft'/></Children></ListPanel>
  </Children></Widget>
</Children></Widget>";
    }

    [PrefabExtension("SPConversation", "descendant::Widget[@Id='CharacterNameContainer']/Children")]
    public sealed class ConversationNumberPatch : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;
        [PrefabExtensionText]
        public string Xml => @"
<TextWidget DoNotAcceptEvents='true' WidthSizePolicy='CoverChildren' HeightSizePolicy='Fixed' SuggestedHeight='70' HorizontalAlignment='Right' MarginRight='25' Brush='Conversation.HeaderText' Brush.TextHorizontalAlignment='Right' Text='@MilitaryGloryConversationNumber' IsVisible='@MilitaryGloryConversationHasNumber'/>";
    }

    [PrefabExtension("PartyScreen", "descendant::PartyScreenWidget[@Id='PartyScreen']/Children/*[last()]")]
    public sealed class PartyScreenPatch : PrefabExtensionInsertPatch
    {
        public override InsertType Type => InsertType.Append;
        [PrefabExtensionText]
        public string Xml => @"
<Widget WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' IsVisible='@MilitaryGloryIsOpen'><Children>
  <Widget WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' Sprite='BlankWhiteSquare' Color='#000000B0'/>
    <Widget WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='900' SuggestedHeight='620' HorizontalAlignment='Center' VerticalAlignment='Center' Sprite='inventory_tooltip_9' ExtendTop='10' ExtendLeft='10' ExtendRight='10' ExtendBottom='10'><Children>
      <TextWidget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='52' MarginLeft='24' MarginRight='70' MarginTop='16' Text='@MilitaryGlorySelectedName' Brush='InventoryDefaultFontBrush' Brush.FontSize='26' Brush.TextColor='#E1E1E1FF' Brush.TextHorizontalAlignment='Center' Brush.TextVerticalAlignment='Center'/>
      <ButtonWidget WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='42' SuggestedHeight='42' HorizontalAlignment='Right' VerticalAlignment='Top' MarginRight='14' MarginTop='12' Brush='Inventory.ItemPreview.CloseButton' Command.Click='ExecuteCloseMilitaryGlory'/>
      <ListPanel WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='38' MarginLeft='35' MarginRight='35' MarginTop='78' StackLayout.LayoutMethod='HorizontalLeftToRight'><Children><TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='280' Text='@MilitaryGloryHeaderName' Brush='Party.Text.Tuple'/><TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='70' Text='@MilitaryGloryHeaderNumber' Brush='Party.Text.Tuple'/><TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='80' Text='@MilitaryGloryHeaderKills' Brush='Party.Text.Tuple'/><TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='90' Text='@MilitaryGloryHeaderWounds' Brush='Party.Text.Tuple'/><TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='90' Text='@MilitaryGloryHeaderStatus' Brush='Party.Text.Tuple'/><TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='220' Text='@MilitaryGloryHeaderAction' Brush='Party.Text.Tuple'/></Children></ListPanel>
      <ScrollablePanel WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='465' MarginLeft='30' MarginRight='45' MarginTop='120' VerticalAlignment='Top' AutoHideScrollBars='true' MouseScrollAxis='Vertical' OnlyAcceptScrollEventIfCanScroll='true' ClipContents='true' ClipRect='MilitaryGloryClip' InnerPanel='MilitaryGloryClip\MilitaryGloryList' VerticalScrollbar='..\MilitaryGloryScrollbar\Scrollbar'><Children>
        <Widget Id='MilitaryGloryClip' WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' ClipContents='true'><Children><ListPanel Id='MilitaryGloryList' DataSource='{MilitaryGlorySoldiers}' WidthSizePolicy='StretchToParent' HeightSizePolicy='CoverChildren' StackLayout.LayoutMethod='VerticalTopToBottom'><ItemTemplate>
          <Widget WidthSizePolicy='StretchToParent' HeightSizePolicy='Fixed' SuggestedHeight='38' Sprite='BlankWhiteSquare_9' Color='#332719CC' MarginBottom='2'><Children>
            <TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='270' MarginLeft='10' Text='@TroopName' Brush='Party.Text.Tuple'/><TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='70' MarginLeft='280' Text='@Number' Brush='Party.Text.Tuple'/><TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='80' MarginLeft='350' Text='@Defeats' Brush='Party.Text.Tuple'/><TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='90' MarginLeft='430' Text='@Wounds' Brush='Party.Text.Tuple'/><TextWidget WidthSizePolicy='Fixed' HeightSizePolicy='StretchToParent' SuggestedWidth='90' MarginLeft='520' Text='@Status' Brush='Party.Text.Tuple'/>
            <ButtonWidget WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='42' SuggestedHeight='30' MarginLeft='620' VerticalAlignment='Center' IsVisible='@IsOutsideMainParty' Brush='ButtonLeftArrowBrush1' Command.Click='ExecuteMoveLeft'/>
            <ButtonWidget WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='42' SuggestedHeight='30' MarginLeft='666' VerticalAlignment='Center' IsVisible='@IsInMainParty' Brush='ButtonRightArrowBrush1' Command.Click='ExecuteMoveRight'/>
            <ButtonWidget WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='64' SuggestedHeight='50' MarginLeft='734' VerticalAlignment='Center' IsVisible='@CanTalk' Brush='Party.TalkSlot.Background' DoNotPassEventsToChildren='true' UpdateChildrenStates='true' Command.Click='ExecuteTalk'><Children><Widget DoNotAcceptEvents='true' WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedWidth='42' SuggestedHeight='42' HorizontalAlignment='Center' VerticalAlignment='Center' Sprite='PartyScreen\talk_icon' HueFactor='10' SaturationFactor='60' ValueFactor='20'/><HintWidget DataSource='{TalkHint}' WidthSizePolicy='StretchToParent' HeightSizePolicy='StretchToParent' Command.HoverBegin='ExecuteBeginHint' Command.HoverEnd='ExecuteEndHint'/></Children></ButtonWidget>
          </Children></Widget>
        </ItemTemplate></ListPanel></Children></Widget>
      </Children></ScrollablePanel>
      <Standard.VerticalScrollbar Id='MilitaryGloryScrollbar' WidthSizePolicy='Fixed' HeightSizePolicy='Fixed' SuggestedHeight='465' HorizontalAlignment='Right' VerticalAlignment='Top' MarginRight='25' MarginTop='120'/>
    </Children></Widget>
</Children></Widget>";
    }
}
