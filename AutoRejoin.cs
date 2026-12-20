// 斷線自動重新加入（[Network] AutoRejoin）。
//
// 唯讀規則的例外（使用者 2026-12-17 決定）：只呼叫遊戲本來就在用的「加入房間」流程
// LobbyData.Join(lobby, callback)，和使用者自己點「加入」一樣。不送聊天、不建房、不邀請、不碰數值或物品。
// 查詢只用 RequestData（讀房間資料）和好友的遊戲資訊（GetFriendGamePlayed）。
//
// 流程：非自願掉線 → 先等遊戲自己的 LastLobbyJoin 約 5 秒 → 原房間還在就加入原房間
// → 不在就找原成員目前所在的房間（原成員最多者優先）→ 都找不到就 10、30、60、120 秒、之後每 5 分鐘重試，
// 最多 30 分鐘。使用者自己離開、AskedToLeave、被踢／封鎖、使用者自己加入別的房間時不啟動或立刻停止。
// 決策邏輯在 RejoinPlanner（純函式，自動測試第 8、9 項）。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Heathen.SteamworksIntegration;
using Steamworks;
using UnityEngine;

namespace BongoCatChatLog
{
    internal sealed class AutoRejoin
    {
        private enum State { Idle, WaitGame, CheckOriginal, Probe, Joining, Backoff }

        public Func<bool> IsEnabled = () => true;
        public Action<string> Notice; // 聊天視窗的灰色系統訊息

        private State _state = State.Idle;

        // 原本的房間（在房間裡時每 5 秒快取一次）
        private ulong _originalLobby;
        private readonly HashSet<ulong> _originalMembers = new HashSet<ulong>();
        private float _nextCache;
        private float _lastCacheAt = -9999f; // 最後一次在房間裡更新快取的時間
        private bool _originalKnownGone;

        // Steam 伺服器斷線期間；斷線當下是否不在房間裡（恢復時用來判斷要不要啟動）
        private bool _serversDown;
        private bool _outOfLobbyAtServerDisconnect;

        // 不啟動的原因（自願離開等）；進入任何房間後清除
        private bool _noRejoin;
        private string _noRejoinReason = "";

        private readonly HashSet<ulong> _blacklist = new HashSet<ulong>();
        private readonly List<float> _joinTimes = new List<float>();
        private float _startedAt, _nextAt, _deadline, _joinStartedAt, _gamePendingSince = -1f;
        private int _failures;
        private string _startReason = "";

        // 確認原房間是否存在：null = 還沒有回應
        private bool? _originalExists;
        // 查詢原成員所在的房間
        private readonly List<MemberLobby> _seen = new List<MemberLobby>();
        private readonly Dictionary<ulong, bool?> _probe = new Dictionary<ulong, bool?>();
        // 每輪查到的每位原成員（只用來寫 [REJOIN] 明細）
        private sealed class Looked { public ulong Member; public string Name; public bool HasGame; public ulong Lobby; public uint AppId; }
        private readonly List<Looked> _looked = new List<Looked>();
        private uint _appId;

        // 進行中的加入
        private ulong _target;
        private RejoinChoice _targetChoice;
        private ulong _lastSuccessLobby;
        private float _lastSuccessAt = -999f;

        // 遊戲的 LastLobbyJoin（由 NetPatches 的 prefix 記下），用來判斷它是不是還在重新加入
        internal static UnityEngine.Object GameRejoiner;
        private static FieldInfo _awaitingField;

        private static float Now => Time.unscaledTime;

        // ---------------- 狀態 ----------------

        public bool Active => _state != State.Idle;
        public int CachedMembers => _originalMembers.Count;

        public string Describe()
        {
            var sb = new StringBuilder();
            string st;
            switch (_state)
            {
                case State.Idle: st = "閒置中"; break;
                case State.WaitGame: st = $"等待遊戲自己重新加入（{Math.Max(0, _nextAt - Now):0} 秒）"; break;
                case State.CheckOriginal: st = $"確認原房間 {_originalLobby} 是否還在"; break;
                case State.Probe: st = $"查詢原成員所在的房間（{_probe.Count} 個）"; break;
                case State.Joining: st = $"加入中（房間 {_target}）"; break;
                case State.Backoff: st = $"等待中，下次重試 {DateTime.Now.AddSeconds(Math.Max(0, _nextAt - Now)):HH:mm:ss}（{Math.Max(0, _nextAt - Now):0} 秒後）"; break;
                default: st = _state.ToString(); break;
            }
            sb.Append($"AutoRejoin：{(IsEnabled() ? "開啟" : "關閉")}，{st}");
            if (Active) sb.Append($"，已試 {(Now - _startedAt) / 60f:0.0} 分鐘、找不到 {_failures} 次（原因：{_startReason}）");
            sb.AppendLine();
            sb.AppendLine($"  已快取的原房間：{(_originalLobby == 0 ? "無" : _originalLobby.ToString())}" +
                          $"{(_originalKnownGone ? "（已不存在）" : "")}，原成員 {_originalMembers.Count} 人（不含自己）" +
                          (_originalLobby != 0 && DebugLog.CurrentLobbyId() == 0
                              ? $"，{(Now - _lastCacheAt) / 60f:0.0} 分鐘前更新（超過 {RejoinPlanner.OriginalStaleAfter / 60f:0} 分鐘就不用來啟動）" : ""));
            sb.AppendLine($"  黑名單 {_blacklist.Count} 個房間；最近 1 分鐘加入 {_joinTimes.Count(t => Now - t < 60f)} 次（上限 {RejoinPlanner.MaxJoinsPerMinute}）" +
                          (_noRejoin ? $"；不自動重新加入：{_noRejoinReason}" : ""));
            return sb.ToString();
        }

        private void Say(string text)
        {
            DebugLog.Write("REJOIN", text);
            Plugin.Log.LogInfo("[REJOIN] " + text);
            try { Notice?.Invoke(text); } catch { }
        }

        private static void Log(string text) => DebugLog.Write("REJOIN", text);

        // ---------------- 每幀 ----------------

        public void Tick()
        {
            float now = Now;
            ulong current = DebugLog.CurrentLobbyId();

            if (current != 0 && now >= _nextCache)
            {
                _nextCache = now + 5f;
                CacheLobby(current);
            }

            if (_state == State.Idle) return;

            if (!IsEnabled()) { Stop("AutoRejoin 已在設定裡關閉", true); return; }

            if (current != 0 && _state != State.Joining)
            {
                if (current == _originalLobby && _state == State.WaitGame)
                    Stop($"遊戲已自動重新加入原本的房間 {current}，插件不動作", false);
                else
                    Stop($"已經在房間 {current} 裡，停止自動重新加入", _state != State.WaitGame);
                return;
            }

            if (now - _startedAt > RejoinPlanner.GiveUpAfter && _state != State.Joining)
            {
                GiveUp("");
                return;
            }

            switch (_state)
            {
                case State.WaitGame:
                case State.Backoff:
                    if (now >= _nextAt) BeginAttempt();
                    break;
                case State.CheckOriginal:
                    if (_originalExists == true) TryJoin(_originalLobby, null);
                    else if (_originalExists == false || now >= _deadline)
                    {
                        Log(_originalExists == false ? $"原房間 {_originalLobby} 已不存在" : $"原房間 {_originalLobby} 沒有回應（5 秒）");
                        if (_originalExists == false) _originalKnownGone = true;
                        StartProbe();
                    }
                    break;
                case State.Probe:
                    if (now >= _deadline || _probe.Values.All(v => v.HasValue)) FinishProbe();
                    break;
                case State.Joining:
                    if (now - _joinStartedAt > 20f) OnJoinResult(_target, null, false);
                    break;
            }
        }

        private void CacheLobby(ulong current)
        {
            try
            {
                var lobby = LobbyData.Current;
                ulong me = UserData.Me.id.m_SteamID;
                var members = new HashSet<ulong>();
                foreach (var m in lobby.Members ?? new LobbyMemberData[0])
                {
                    ulong id = m.user.id.m_SteamID;
                    if (id != 0 && id != me) members.Add(id);
                }
                if (current != _originalLobby)
                {
                    _originalLobby = current;
                    _originalKnownGone = false;
                    _originalMembers.Clear();
                }
                // 成員可能短暫讀不到；只增不減，換房間時才清空
                foreach (var id in members) _originalMembers.Add(id);
                _lastCacheAt = Now;
            }
            catch (Exception e) { DebugLog.Error($"快取房間成員失敗: {e.Message}"); }
        }

        // ---------------- 啟動／停止 ----------------

        private bool TryStart(RejoinTrigger trigger, int stateChange, ulong lobby)
        {
            ulong current = DebugLog.CurrentLobbyId();
            var ctx = new StartContext
            {
                Enabled = IsEnabled(),
                InLobby = current != 0 && current != lobby,
                NoRejoin = _noRejoin,
                NoRejoinReason = _noRejoinReason,
                HasOriginal = _originalLobby != 0,
                StateChange = stateChange,
                OutOfLobbyAtServerDisconnect = _outOfLobbyAtServerDisconnect,
                // 掉線時（SelfDisconnected）房間是剛剛才離開的；_lastCacheAt 最多落後 5 秒
                OriginalAgeSeconds = _originalLobby == 0 ? 0f : Now - _lastCacheAt,
            };
            if (!RejoinPlanner.ShouldStart(trigger, ctx, out var reason))
            {
                Log($"不啟動：{reason}（{trigger}）");
                return false;
            }
            _state = State.WaitGame;
            _startReason = reason;
            _startedAt = Now;
            _nextAt = Now + RejoinPlanner.GameRetryWait;
            _failures = 0;
            _gamePendingSince = -1f;
            return true;
        }

        private void Stop(string why, bool notice)
        {
            if (notice) Say(why); else Log(why);
            _state = State.Idle;
            _target = 0;
            _probe.Clear();
            _seen.Clear();
        }

        // 放棄、使用者取消、使用者自己離開等：原房間和原成員都不再使用
        private void ClearOriginal(string why)
        {
            if (_originalLobby == 0 && _originalMembers.Count == 0) return;
            Log($"清除原房間快取（{why}）：房間 {_originalLobby}、原成員 {_originalMembers.Count} 人");
            _originalLobby = 0;
            _originalMembers.Clear();
            _originalKnownGone = false;
            _lastCacheAt = -9999f;
        }

        private void GiveUp(string what)
        {
            Stop($"{what}放棄自動重新加入（已試 {RejoinPlanner.GiveUpAfter / 60f:0} 分鐘）", true);
            ClearOriginal("放棄自動重新加入");
        }

        public void Cancel()
        {
            if (_state == State.Idle) { Log("取消自動重新加入：目前沒有進行中"); return; }
            MarkNoRejoin("使用者按下「取消自動重新加入」", 0);
        }

        // 自願離開、AskedToLeave、使用者自己加入別的房間…：直到下次進入房間前都不自動重新加入
        public void MarkNoRejoin(string reason, ulong lobby)
        {
            _noRejoin = true;
            _noRejoinReason = reason;
            if (_state != State.Idle) Stop($"停止自動重新加入：{reason}", true);
            else Log($"記下：{reason}（之後掉線不自動重新加入，直到下次進入房間）");
            ClearOriginal(reason);
        }

        // ---------------- Steam 事件（SteamEvents 轉發） ----------------

        public void OnSelfStateChange(LobbyData lobby, EChatMemberStateChange changes)
        {
            int c = (int)changes;
            ulong id = SteamEvents.SafeId(lobby);
            if ((c & (RejoinPlanner.Kicked | RejoinPlanner.Banned)) != 0)
            {
                MarkNoRejoin($"被踢出或封鎖（{RejoinPlanner.Short(c)}）", id);
                return;
            }
            if (id != 0 && id != _originalLobby && _originalLobby == 0) { _originalLobby = id; _lastCacheAt = Now; }
            if (_state != State.Idle) return;
            if (TryStart(RejoinTrigger.SelfDisconnected, c, id))
                Say($"斷線：{_startReason}，先等遊戲自動重新加入（{RejoinPlanner.GameRetryWait:0} 秒）");
        }

        public void OnEnterFailed(ulong lobby, EChatRoomEnterResponse response)
        {
            if (_state == State.Joining && lobby == _target) { OnJoinResult(lobby, response, false); return; }
            if (lobby == 0 || lobby != _originalLobby) return;

            if ((int)response == 2) _originalKnownGone = true;
            if (RejoinPlanner.BlacklistOn(response)) _blacklist.Add(lobby);

            if (_state == State.WaitGame)
            {
                Backoff($"斷線：{RejoinPlanner.Describe(response)}", "找原成員所在的房間");
            }
            else if (_state == State.Idle && TryStart(RejoinTrigger.GameRejoinFailed, 0, lobby))
            {
                Backoff($"斷線：{RejoinPlanner.Describe(response)}", "找原成員所在的房間");
            }
        }

        public void OnEnterSuccess(ulong lobby)
        {
            _noRejoin = false;
            _noRejoinReason = "";
            if (_state == State.Joining && lobby == _target) OnJoinResult(lobby, (EChatRoomEnterResponse)1, false);
        }

        // 斷線當下就不在房間裡（而且 10 秒內沒有在房間裡更新過快取）→ 恢復時不啟動。
        // 斷線的瞬間房間可能先一步變成無效，所以用「最近 10 秒還在房間裡」當作斷線時在房間裡。
        public void OnServersDisconnected()
        {
            if (_serversDown) return; // 斷線期間可能收到多次，只看第一次
            _serversDown = true;
            ulong current = DebugLog.CurrentLobbyId();
            _outOfLobbyAtServerDisconnect = current == 0 && Now - _lastCacheAt > 10f;
            Log($"Steam 伺服器斷線，當下{(current != 0 ? $"在房間 {current} 裡" : _outOfLobbyAtServerDisconnect ? "不在房間裡" : $"剛離開房間 {_originalLobby}（{Now - _lastCacheAt:0} 秒前還在）")}");
        }

        public void OnServersConnected()
        {
            _serversDown = false;
            bool started = _state == State.Idle && DebugLog.CurrentLobbyId() == 0
                           && TryStart(RejoinTrigger.ServersReconnected, 0, 0); // 斷線時不在房間 → ShouldStart 擋下
            _outOfLobbyAtServerDisconnect = false;
            if (started)
                Say($"Steam 伺服器恢復連線但不在房間裡，先等遊戲自動重新加入（{RejoinPlanner.GameRetryWait:0} 秒）");
        }

        // LobbyDataUpdate_t：member == lobby 代表是房間資料；success = false 代表房間不存在
        public void OnLobbyDataUpdate(ulong lobby, ulong member, bool success)
        {
            if (member != lobby) return;
            if (_state == State.CheckOriginal && lobby == _originalLobby) _originalExists = success;
            if (_state == State.Probe && _probe.ContainsKey(lobby)) _probe[lobby] = success;
        }

        // ---------------- 遊戲流程（NetPatches 的 prefix 轉發） ----------------

        public void OnUserJoinAction(string what) => MarkNoRejoin($"使用者自己加入房間（{what}）", 0);

        // 遊戲因 kick list 或房間已關閉而再離開：這個房間列入黑名單
        public void OnRejectedByLobby(ulong lobby, string why)
        {
            if (lobby == 0) return;
            _blacklist.Add(lobby);
            if (lobby == _lastSuccessLobby && Now - _lastSuccessAt < 60f)
            {
                _lastSuccessLobby = 0;
                _state = State.Backoff;
                _nextAt = Now;
                Backoff($"房間 {lobby} 不讓我們留下（{why}），已列入黑名單", "找其他房間");
            }
            else Log($"房間 {lobby} 列入黑名單（{why}）");
        }

        // ---------------- 每一輪嘗試 ----------------

        private static bool GameRejoinPending()
        {
            try
            {
                var inst = GameRejoiner;
                if (inst == null) return false; // Unity 的 null 判斷：物件已銷毀也算 null
                if (_awaitingField == null) _awaitingField = AccessTools.Field(inst.GetType(), "_awaitingLobbyData");
                return _awaitingField != null && (bool)_awaitingField.GetValue(inst);
            }
            catch { return false; }
        }

        private void BeginAttempt()
        {
            float now = Now;
            // 遊戲自己的重新加入還在等房間資料：同時加入會互相干擾，先讓它（最多 30 秒）
            if (GameRejoinPending())
            {
                if (_gamePendingSince < 0) _gamePendingSince = now;
                if (now - _gamePendingSince < 30f)
                {
                    Log("遊戲自己的重新加入還在進行，5 秒後再看");
                    _state = State.Backoff;
                    _nextAt = now + 5f;
                    return;
                }
                Log("遊戲自己的重新加入超過 30 秒沒有結果，插件接手");
            }

            if (_originalLobby != 0 && !_originalKnownGone && !_blacklist.Contains(_originalLobby))
            {
                _originalExists = null;
                bool sent = false;
                try { sent = ((LobbyData)_originalLobby).RequestData(); } catch { }
                Log($"確認原房間 {_originalLobby} 是否還在（RequestData {(sent ? "已送出" : "失敗")}）");
                _state = State.CheckOriginal;
                _deadline = now + (sent ? 5f : 0f);
                return;
            }
            StartProbe();
        }

        private void StartProbe()
        {
            _seen.Clear();
            _probe.Clear();
            _looked.Clear();
            uint appId = 0;
            try { appId = SteamUtils.GetAppID().m_AppId; } catch { }
            _appId = appId;
            foreach (ulong m in _originalMembers)
            {
                try
                {
                    string name = m.ToString();
                    try { var n = UserData.Get(m).Name; if (!string.IsNullOrEmpty(n)) name = n; } catch { }
                    var looked = new Looked { Member = m, Name = name };
                    _looked.Add(looked);
                    if (!SteamFriends.GetFriendGamePlayed(new CSteamID(m), out FriendGameInfo_t info)) continue;
                    ulong lobby = info.m_steamIDLobby.m_SteamID;
                    uint app = info.m_gameID.AppID().m_AppId;
                    looked.HasGame = true;
                    looked.Lobby = lobby;
                    looked.AppId = app;
                    if (lobby == 0) continue;
                    _seen.Add(new MemberLobby { Member = m, MemberName = name, Lobby = lobby, AppId = app });
                    if (app == appId && lobby != _originalLobby && !_blacklist.Contains(lobby) && !_probe.ContainsKey(lobby) && _probe.Count < 8)
                        _probe[lobby] = null;
                }
                catch { }
            }
            if (_probe.Count == 0)
            {
                LogLooked(false);
                Backoff($"找不到原成員所在的房間（原成員 {_originalMembers.Count} 人，查到 {_seen.Count} 人在房間裡）", "再找一次");
                return;
            }
            foreach (var lobby in _probe.Keys.ToList())
            {
                try { ((LobbyData)lobby).RequestData(); } catch { }
            }
            Log($"原成員在 {_probe.Count} 個房間裡，確認房間資料：{string.Join(", ", _probe.Keys.Select(x => x.ToString()).ToArray())}");
            _state = State.Probe;
            _deadline = Now + 4f;
        }

        // [REJOIN] 明細（只寫 Debug 紀錄檔）：每位原成員的 SteamID 後 6 碼、名字、房間、AppID 和這個房間的結果
        private void LogLooked(bool probed)
        {
            int inLobby = _looked.Count(x => x.Lobby != 0);
            Log($"查詢原成員：{_looked.Count} 人，{inLobby} 人在房間裡（本遊戲 AppID {_appId}；原房間 {_originalLobby}{(_originalKnownGone ? " 已不存在" : "")}）");
            foreach (var x in _looked)
            {
                string id = (x.Member % 1000000).ToString("000000");
                string where = x.HasGame ? $"lobby={x.Lobby} app={x.AppId}" : "沒有遊戲資訊";
                Log($"  …{id} {x.Name}：{where} → {LookedResult(x, probed)}");
            }
        }

        private string LookedResult(Looked x, bool probed)
        {
            if (!x.HasGame) return "沒在玩遊戲、離線或不是好友（查不到）";
            if (x.Lobby == 0) return "在玩但不在房間裡";
            if (x.AppId != _appId) return "別的遊戲";
            if (_blacklist.Contains(x.Lobby)) return "黑名單";
            if (x.Lobby == _originalLobby)
                return _originalKnownGone ? "就是原房間（已不存在，排除）" : "就是原房間（沒有確認到不存在）";
            if (!_probe.TryGetValue(x.Lobby, out var ok)) return "超過一輪查詢上限 8 個房間（未確認）";
            if (!probed) return "查詢中";
            return ok == true ? "可加入" : ok == false ? "不存在" : "沒有回應（4 秒，仍列入候選）";
        }

        private void FinishProbe()
        {
            uint appId = 0;
            try { appId = SteamUtils.GetAppID().m_AppId; } catch { }
            var gone = new HashSet<ulong>(_blacklist);
            if (_originalKnownGone) gone.Add(_originalLobby);
            foreach (var kv in _probe) if (kv.Value == false) gone.Add(kv.Key);
            LogLooked(true);
            var choice = RejoinPlanner.Choose(_originalMembers, _seen, appId, gone,
                id => SteamMatchmaking.GetLobbyOwner(new CSteamID(id)).m_SteamID);
            if (choice == null)
            {
                Backoff("原成員所在的房間都不能加入", "再找一次");
                return;
            }
            TryJoin(choice.Lobby, choice);
        }

        private void TryJoin(ulong lobby, RejoinChoice choice)
        {
            float now = Now;
            if (!RejoinPlanner.JoinAllowed(_joinTimes, now))
            {
                Log($"1 分鐘內已加入 {RejoinPlanner.MaxJoinsPerMinute} 次，20 秒後再試");
                _state = State.Backoff;
                _nextAt = now + 20f;
                return;
            }
            _joinTimes.Add(now);
            _target = lobby;
            _targetChoice = choice;
            _joinStartedAt = now;
            _state = State.Joining;
            Log(choice == null ? $"加入原本的房間 {lobby}"
                : $"加入 {choice.ViaName} 所在的房間 {lobby}（原成員 {choice.OriginalMembers} 人{(choice.OwnerIsOriginal ? "，房主是原成員" : "")}）");
            try
            {
                // 和遊戲的 LastLobbyJoin、好友清單「加入」用的是同一個方法
                LobbyData.Join((LobbyData)lobby, (enter, ioError) =>
                {
                    try { OnJoinResult(lobby, enter.Response, ioError); }
                    catch (Exception e) { DebugLog.Error($"處理加入結果失敗: {e.Message}"); }
                });
            }
            catch (Exception e)
            {
                DebugLog.Error($"LobbyData.Join 失敗: {e.Message}");
                OnJoinResult(lobby, null, true);
            }
        }

        // response = null：逾時或呼叫失敗
        private void OnJoinResult(ulong lobby, EChatRoomEnterResponse? response, bool ioError)
        {
            if (_state != State.Joining || lobby != _target) return;
            var choice = _targetChoice;
            _target = 0;
            _targetChoice = null;

            if (response.HasValue && (int)response.Value == 1 && !ioError)
            {
                _lastSuccessLobby = lobby;
                _lastSuccessAt = Now;
                Stop(choice == null ? "已自動重新加入原本的房間"
                    : $"已自動加入 {choice.ViaName} 所在的房間（原成員 {choice.OriginalMembers} 人）", true);
                return;
            }

            string why = !response.HasValue ? (ioError ? "呼叫失敗" : "20 秒沒有回應") : RejoinPlanner.Describe(response.Value) + (ioError ? "，IO 錯誤" : "");
            if (response.HasValue && RejoinPlanner.BlacklistOn(response.Value)) _blacklist.Add(lobby);
            if (choice == null)
            {
                if (response.HasValue && (int)response.Value == 2) _originalKnownGone = true;
                Log($"加入原本的房間失敗：{why}，改找原成員所在的房間");
                StartProbe();
                return;
            }
            Backoff($"加入 {choice.ViaName} 所在的房間失敗：{why}", "再找一次");
        }

        private void Backoff(string what, string next)
        {
            float delay = RejoinPlanner.BackoffSeconds(_failures);
            _failures++;
            float left = RejoinPlanner.GiveUpAfter - (Now - _startedAt);
            if (left <= 0)
            {
                GiveUp($"{what}；");
                return;
            }
            delay = Math.Min(delay, left);
            _state = State.Backoff;
            _nextAt = Now + delay;
            Say($"{what}，{delay:0} 秒後{next}");
        }
    }
}
