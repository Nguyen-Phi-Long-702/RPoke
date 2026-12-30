using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PokeMaster.Data;
using UnityEngine;
using UnityEngine.Networking;

namespace PokeMaster.Network
{
    /// <summary>
    /// Live REST API + WebSocket client connecting Unity Game Client <-> Node.js Express Game Server <-> MongoDB.
    /// Synchronizes player profile/currencies/team, live Events created on Web Admin, Announcements, Server Mails,
    /// Shop Goods, Rankings, and World Chat in real time.
    /// </summary>
    public class GameServerClient : MonoBehaviour
    {
        public static GameServerClient Instance { get; private set; }

        [SerializeField] private string apiBaseUrl = "http://localhost:5000/api";
        [SerializeField] private string wsUrl = "ws://localhost:5000/ws";

        public event Action<string> OnServerToastNotification;

        private ClientWebSocket _ws;
        private CancellationTokenSource _wsCts;
        private readonly ConcurrentQueue<string> _incomingWsMessages = new ConcurrentQueue<string>();
        private bool _syncInProgress;
        private bool _syncPending;
        private bool _bootstrapInProgress;
        private float _nextReconnectTime;

        #region Wire Payloads
#pragma warning disable CS0649

        [Serializable]
        private class AuthRequestDto
        {
            public string accountCode;
            public string trainerName;
            public int level;
            public int vipLevel;
            public int diamonds;
            public int gold;
            public int stamina;
            public int maxStamina;
            public int combatPower;
            public string guildName;
        }

        [Serializable]
        private class PlayerServerDto
        {
            public string _id;
            public string accountCode;
            public string trainerName;
            public int level;
            public int exp;
            public int expMax;
            public int vipLevel;
            public int diamonds;
            public int gold;
            public int stamina;
            public int maxStamina;
            public int arenaCoins;
            public int guildCoins;
            public int flashCoins;
            public int combatPower;
            public string guildName;
            public string[] claimedKeys;
            public bool starterSelected;
            public string selectedCharacterKey;
            public string selectedCharacterName;
            public int starterPetId;
            public int[] ownedPetIds;
            public ActiveQuestState[] activeQuests;
            public int[] completedQuestIds;
            public int battleWins;
            public int battleLosses;
            public int totalBattles;
            public int pokedexCount;
            public string signaturePokemon;
            public string activeMountName;
            public int activeCompanionPetId;
            public int[] unlockedTitles;
            public int equippedTitleId;
        }

        [Serializable]
        private class BootstrapResponseDto
        {
            public bool ok;
            public PlayerServerDto player;
            public EventCfgDto[] events;
            public LiveAnnouncementDto[] announcements;
            public MailCfgDto[] mails;
            public ShopGoodDto[] shopGoods;
            public LiveLeaderboardEntryDto[] rankings;
            public LiveChatMessageDto[] chat;
        }

        [Serializable]
        private class EventsListWrapper { public EventCfgDto[] events; }
        [Serializable]
        private class AnnouncementsListWrapper { public LiveAnnouncementDto[] announcements; }
        [Serializable]
        private class MailsListWrapper { public MailCfgDto[] mails; }
        [Serializable]
        private class ShopListWrapper { public ShopGoodDto[] shopGoods; }
        [Serializable]
        private class RankingsListWrapper { public LiveLeaderboardEntryDto[] rankings; }
        [Serializable]
        private class ChatListWrapper { public LiveChatMessageDto[] chat; }

        [Serializable]
        private class SyncPlayerRequestDto
        {
            public string accountCode;
            public string trainerName;
            public int level;
            public int vipLevel;
            public int diamonds;
            public int gold;
            public int stamina;
            public int maxStamina;
            public int arenaCoins;
            public int guildCoins;
            public int flashCoins;
            public int combatPower;
            public string guildName;
            public string activeMountName;
            public int activeCompanionPetId;
            public int equippedTitleId;
            public string[] claimedKeys;
        }

        [Serializable]
        private class ChatPostDto
        {
            public string accountCode;
            public string channel;
            public string senderName;
            public int senderLevel;
            public int senderVip;
            public string message;
        }

        [Serializable]
        private class WsEnvelopeDto
        {
            public string type;
            public string message;
        }

#pragma warning restore CS0649
        #endregion

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            Instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            if (Instance != null) return;
            var go = new GameObject("PokeMaster_GameServerClient");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<GameServerClient>();
        }

        [Serializable]
        private class ServerEndpointConfigDto
        {
            public string apiBaseUrl;
            public string wsUrl;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            DontDestroyOnLoad(gameObject);
            ApplyRuntimeServerConfigOverride();
            AuthenticGameDataManager.EnsureInitialized();
        }

        private void ApplyRuntimeServerConfigOverride()
        {
            var cfgAsset = Resources.Load<TextAsset>("server_config");
            if (cfgAsset == null || string.IsNullOrWhiteSpace(cfgAsset.text)) return;
            try
            {
                var cfg = JsonUtility.FromJson<ServerEndpointConfigDto>(cfgAsset.text);
                if (cfg != null)
                {
                    if (!string.IsNullOrWhiteSpace(cfg.apiBaseUrl))
                        apiBaseUrl = cfg.apiBaseUrl.Trim().TrimEnd('/');
                    if (!string.IsNullOrWhiteSpace(cfg.wsUrl))
                        wsUrl = cfg.wsUrl.Trim();
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[GameServerClient] Failed parsing Resources/server_config.json: {ex.Message}");
            }
        }

        private void Start()
        {
            string savedAcct = PlayerPrefs.GetString("PM_Server_AccountCode", "");
            if (string.IsNullOrEmpty(savedAcct))
            {
                savedAcct = $"PM#{UnityEngine.Random.Range(10000000, 99999999)}";
                PlayerPrefs.SetString("PM_Server_AccountCode", savedAcct);
                PlayerPrefs.Save();
            }
            AuthenticGameDataManager.Player.accountCode = savedAcct;

            StartCoroutine(BootstrapFromServerCoroutine());
            ConnectWebSocket();
        }

        private void Update()
        {
            while (_incomingWsMessages.TryDequeue(out string rawMsg))
            {
                HandleWebSocketMessageOnMainThread(rawMsg);
            }

            if ((_ws == null || (_ws.State != WebSocketState.Open && _ws.State != WebSocketState.Connecting)) &&
                Time.unscaledTime >= _nextReconnectTime)
            {
                _nextReconnectTime = Time.unscaledTime + 8f;
                if (!_bootstrapInProgress)
                    StartCoroutine(BootstrapFromServerCoroutine());
                ConnectWebSocket();
            }
        }

        private void OnDestroy()
        {
            DisconnectWebSocket();
            if (Instance == this) Instance = null;
        }

        public void SyncPlayerToServer()
        {
            if (!gameObject.activeInHierarchy) return;
            if (_syncInProgress)
            {
                _syncPending = true;
                return;
            }
            StartCoroutine(SyncPlayerCoroutine());
        }

        public void RefreshAllFromServer()
        {
            if (!gameObject.activeInHierarchy || _bootstrapInProgress) return;
            StartCoroutine(BootstrapFromServerCoroutine());
        }

        public void Logout()
        {
            PlayerPrefs.DeleteKey("PM_Server_AuthToken");
            string guestAcct = $"PM#{UnityEngine.Random.Range(10000000, 99999999)}";
            PlayerPrefs.SetString("PM_Server_AccountCode", guestAcct);
            PlayerPrefs.SetInt("PM_StarterSelected", 0);
            PlayerPrefs.Save();

            var p = AuthenticGameDataManager.Player;
            p.accountCode = guestAcct;
            p.claimedKeys.Clear();
            p.ownedPetIds.Clear();
            p.bagCounts.Clear();
            p.unlockedTitles.Clear();
            p.equippedTitleId = 0;
            p.activeMountName = "";
            p.activeCompanionPetId = 0;
            p.isServerConnected = false;
            QuestProgressEngine.ResetForAccountSwitch();
            AuthenticGameDataManager.NotifyPlayerStateChanged();
            RefreshAllFromServer();
        }

        public void SendChatMessage(string channel, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var p = AuthenticGameDataManager.Player;
            string safeChannel = string.Equals(channel, "Guild", StringComparison.OrdinalIgnoreCase) ? "Guild" : "World";
            var msgDto = new LiveChatMessageDto
            {
                _id = Guid.NewGuid().ToString("N"),
                channel = safeChannel,
                senderName = p.trainerName,
                senderLevel = p.level,
                senderVip = p.vipLevel,
                message = text.Trim(),
                createdAt = DateTime.UtcNow.ToString("HH:mm")
            };
            if (gameObject.activeInHierarchy)
            {
                p.liveChatMessages.Insert(0, msgDto);
                AuthenticGameDataManager.NotifyPlayerStateChanged();
                StartCoroutine(PostChatCoroutine(msgDto));
            }
        }

        private IEnumerator BootstrapFromServerCoroutine()
        {
            if (_bootstrapInProgress) yield break;
            _bootstrapInProgress = true;

            var p = AuthenticGameDataManager.Player;
            var reqPayload = new AuthRequestDto
            {
                accountCode = p.accountCode,
                trainerName = p.trainerName,
                level = p.level,
                vipLevel = p.vipLevel,
                diamonds = p.diamonds,
                gold = p.gold,
                stamina = p.stamina,
                maxStamina = p.maxStamina,
                combatPower = p.ComputeTotalCombatPower(),
                guildName = p.guildName
            };

            string jsonBody = JsonUtility.ToJson(reqPayload);
            using var req = new UnityWebRequest($"{apiBaseUrl}/client/bootstrap", "POST");
            byte[] raw = Encoding.UTF8.GetBytes(jsonBody);
            req.uploadHandler = new UploadHandlerRaw(raw);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            ApplyBearerHeader(req);
            req.timeout = 5;

            yield return req.SendWebRequest();
            _bootstrapInProgress = false;

            if (req.result != UnityWebRequest.Result.Success)
            {
                p.isServerConnected = false;
                if (req.responseCode == 403)
                    OnServerToastNotification?.Invoke("Account is banned by Administrator.");
                yield break;
            }

            try
            {
                string rawText = req.downloadHandler.text;
                var res = JsonUtility.FromJson<BootstrapResponseDto>(rawText);
                if (res != null && res.ok)
                {
                    p.isServerConnected = true;
                    ApplyServerPlayerSnapshot(res.player, true, false, rawText);
                    ApplyEvents(res.events);
                    ApplyAnnouncements(res.announcements);
                    ApplyMails(res.mails);
                    ApplyShop(res.shopGoods);
                    ApplyRankings(res.rankings);
                    ApplyChat(res.chat);
                    StartCoroutine(FetchEndpointCoroutine("activities", ApplyLiveActivitiesJson));
                    StartCoroutine(FetchEndpointCoroutine("seven-day-gift", ApplyLiveSevenDayGiftJson));
                    AuthenticGameDataManager.NotifyServerDataSynced();
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[GameServerClient] Bootstrap parse warning: {ex.Message}");
            }
        }

        private IEnumerator SyncPlayerCoroutine()
        {
            _syncInProgress = true;
            do
            {
                _syncPending = false;
                var p = AuthenticGameDataManager.Player;
                var claimedArr = new string[p.claimedKeys.Count];
                p.claimedKeys.CopyTo(claimedArr);

                var payload = new SyncPlayerRequestDto
                {
                    accountCode = p.accountCode,
                    trainerName = p.trainerName,
                    level = p.level,
                    vipLevel = p.vipLevel,
                    diamonds = p.diamonds,
                    gold = p.gold,
                    stamina = p.stamina,
                    maxStamina = p.maxStamina,
                    arenaCoins = p.arenaCoins,
                    guildCoins = p.guildCoins,
                    flashCoins = p.flashCoins,
                    combatPower = p.ComputeTotalCombatPower(),
                    guildName = p.guildName,
                    activeMountName = p.activeMountName ?? "",
                    activeCompanionPetId = p.activeCompanionPetId,
                    equippedTitleId = p.equippedTitleId,
                    claimedKeys = claimedArr
                };

                using var req = new UnityWebRequest($"{apiBaseUrl}/client/sync", "POST");
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload)));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                ApplyBearerHeader(req);
                req.timeout = 5;

                yield return req.SendWebRequest();
            } while (_syncPending && gameObject.activeInHierarchy);
            _syncInProgress = false;
        }

        private IEnumerator PostChatCoroutine(LiveChatMessageDto msg)
        {
            var payload = new ChatPostDto
            {
                accountCode = AuthenticGameDataManager.Player.accountCode,
                channel = msg.channel,
                senderName = msg.senderName,
                senderLevel = msg.senderLevel,
                senderVip = msg.senderVip,
                message = msg.message
            };
            using var req = new UnityWebRequest($"{apiBaseUrl}/client/chat", "POST");
            req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload)));
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            ApplyBearerHeader(req);
            req.timeout = 5;
            yield return req.SendWebRequest();
            if (req.result != UnityWebRequest.Result.Success)
            {
                AuthenticGameDataManager.Player.liveChatMessages.RemoveAll(m => m != null && m._id == msg._id);
                AuthenticGameDataManager.NotifyPlayerStateChanged();
                OnServerToastNotification?.Invoke("Failed to send chat message.");
            }
        }

        private IEnumerator FetchEndpointCoroutine(string endpoint, Action<string> onJson)
        {
            using var req = UnityWebRequest.Get($"{apiBaseUrl}/{endpoint}");
            req.timeout = 5;
            yield return req.SendWebRequest();
            if (req.result == UnityWebRequest.Result.Success && !string.IsNullOrEmpty(req.downloadHandler.text))
            {
                onJson?.Invoke(req.downloadHandler.text);
            }
        }

        private void ConnectWebSocket()
        {
            DisconnectWebSocket();
            _wsCts = new CancellationTokenSource();
            _ws = new ClientWebSocket();
            _ = RunWebSocketLoopAsync(_ws, _wsCts.Token);
        }

        private void DisconnectWebSocket()
        {
            var cts = _wsCts;
            var ws = _ws;
            _wsCts = null;
            _ws = null;
            try { cts?.Cancel(); } catch { }
            try { cts?.Dispose(); } catch { }
            try { ws?.Abort(); } catch { }
            try { ws?.Dispose(); } catch { }
        }

        private async Task RunWebSocketLoopAsync(ClientWebSocket socket, CancellationToken ct)
        {
            try
            {
                await socket.ConnectAsync(new Uri(wsUrl), ct);
                byte[] buffer = new byte[16384];
                const int maxMessageBytes = 1024 * 1024;
                using var ms = new MemoryStream();

                while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var seg = new ArraySegment<byte>(buffer);
                    WebSocketReceiveResult result = await socket.ReceiveAsync(seg, ct);
                    if (result.MessageType == WebSocketMessageType.Close)
                        break;
                    if (ms.Length + result.Count > maxMessageBytes)
                    {
                        ms.SetLength(0);
                        break;
                    }
                    ms.Write(buffer, 0, result.Count);
                    if (result.EndOfMessage)
                    {
                        string text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                        ms.SetLength(0);
                        _incomingWsMessages.Enqueue(text);
                    }
                }
            }
            catch
            {
                // Server offline or restarting; Update() will retry seamlessly
            }
        }

        private void HandleWebSocketMessageOnMainThread(string rawJson)
        {
            if (string.IsNullOrEmpty(rawJson)) return;
            try
            {
                var env = JsonUtility.FromJson<WsEnvelopeDto>(rawJson);
                if (env == null || string.IsNullOrEmpty(env.type)) return;

                switch (env.type)
                {
                    case "seven_day_gift_updated":
                        StartCoroutine(FetchEndpointCoroutine("seven-day-gift", txt =>
                        {
                            ApplyLiveSevenDayGiftJson(txt);
                            if (!string.IsNullOrEmpty(env.message))
                                OnServerToastNotification?.Invoke(env.message);
                        }));
                        break;

                    case "activities_updated":
                        StartCoroutine(FetchEndpointCoroutine("activities", txt =>
                        {
                            ApplyLiveActivitiesJson(txt);
                            if (!string.IsNullOrEmpty(env.message))
                                OnServerToastNotification?.Invoke(env.message);
                        }));
                        break;

                    case "events_updated":
                        StartCoroutine(FetchEndpointCoroutine("events", txt =>
                        {
                            var w = JsonUtility.FromJson<EventsListWrapper>(txt);
                            ApplyEvents(w?.events);
                            AuthenticGameDataManager.NotifyServerDataSynced();
                            if (!string.IsNullOrEmpty(env.message))
                                OnServerToastNotification?.Invoke(env.message);
                        }));
                        break;

                    case "announcements_updated":
                        StartCoroutine(FetchEndpointCoroutine("announcements", txt =>
                        {
                            var w = JsonUtility.FromJson<AnnouncementsListWrapper>(txt);
                            ApplyAnnouncements(w?.announcements);
                            AuthenticGameDataManager.NotifyServerDataSynced();
                            if (!string.IsNullOrEmpty(env.message))
                                OnServerToastNotification?.Invoke(env.message);
                        }));
                        break;

                    case "mails_updated":
                        StartCoroutine(FetchEndpointCoroutine($"mails?accountCode={UnityWebRequest.EscapeURL(AuthenticGameDataManager.Player.accountCode)}", txt =>
                        {
                            var w = JsonUtility.FromJson<MailsListWrapper>(txt);
                            ApplyMails(w?.mails);
                            AuthenticGameDataManager.NotifyServerDataSynced();
                            if (!string.IsNullOrEmpty(env.message))
                                OnServerToastNotification?.Invoke(env.message);
                        }));
                        break;

                    case "shop_updated":
                        StartCoroutine(FetchEndpointCoroutine("shop", txt =>
                        {
                            var w = JsonUtility.FromJson<ShopListWrapper>(txt);
                            ApplyShop(w?.shopGoods);
                            AuthenticGameDataManager.NotifyServerDataSynced();
                        }));
                        break;

                    case "player_updated":
                        RefreshAllFromServer();
                        if (!string.IsNullOrEmpty(env.message))
                            OnServerToastNotification?.Invoke(env.message);
                        break;

                    case "rankings_updated":
                        StartCoroutine(FetchEndpointCoroutine("rankings", txt =>
                        {
                            var w = JsonUtility.FromJson<RankingsListWrapper>(txt);
                            ApplyRankings(w?.rankings);
                            AuthenticGameDataManager.NotifyServerDataSynced();
                        }));
                        break;

                    case "chat_message":
                        StartCoroutine(FetchEndpointCoroutine("chat", txt =>
                        {
                            var w = JsonUtility.FromJson<ChatListWrapper>(txt);
                            ApplyChat(w?.chat);
                            AuthenticGameDataManager.NotifyServerDataSynced();
                        }));
                        break;
                }
            }
            catch { }
        }

        private static void ApplyLiveSevenDayGiftJson(string rawJson)
        {
            if (string.IsNullOrEmpty(rawJson)) return;
            AuthenticGameDataManager.LiveSevenDayGiftJson = rawJson;
            AuthenticGameDataManager.NotifyServerDataSynced();
        }

        private static void ApplyLiveActivitiesJson(string rawJson)
        {
            if (string.IsNullOrEmpty(rawJson)) return;
            AuthenticGameDataManager.LiveActivitiesJson = rawJson;
            AuthenticGameDataManager.NotifyServerDataSynced();
        }

        private static void ApplyPlayerDto(PlayerServerDto dto)
        {
            ApplyServerPlayerSnapshot(dto, false);
        }

        private static void ApplyEvents(EventCfgDto[] arr)
        {
            var list = AuthenticGameDataManager.Player.liveServerEvents;
            list.Clear();
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null && arr[i].isActive)
                    list.Add(arr[i]);
        }

        private static void ApplyAnnouncements(LiveAnnouncementDto[] arr)
        {
            var list = AuthenticGameDataManager.Player.liveAnnouncements;
            list.Clear();
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null && arr[i].active)
                    list.Add(arr[i]);
        }

        private static void ApplyMails(MailCfgDto[] arr)
        {
            var list = AuthenticGameDataManager.Player.liveServerMails;
            list.Clear();
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null)
                    list.Add(arr[i]);
        }

        private static void ApplyShop(ShopGoodDto[] arr)
        {
            var list = AuthenticGameDataManager.Player.liveServerShopGoods;
            list.Clear();
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null)
                    list.Add(arr[i]);
        }

        private static void ApplyRankings(LiveLeaderboardEntryDto[] arr)
        {
            var list = AuthenticGameDataManager.Player.liveLeaderboard;
            list.Clear();
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null)
                    list.Add(arr[i]);
        }

        private static void ApplyChat(LiveChatMessageDto[] arr)
        {
            var list = AuthenticGameDataManager.Player.liveChatMessages;
            list.Clear();
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i] != null)
                    list.Add(arr[i]);
        }

        #region Authoritative Auth, Battle, Shop, Gacha & Quest APIs

        [Serializable]
        public class BattleEnemyDto
        {
            public int petId;
            public string name;
            public string rarity;
            public string iconKey;
            public int level;
            public string[] elements;
            public int hp;
            public int patk;
            public int pdef;
            public int spatk;
            public int spdef;
            public int speed;
        }

        [Serializable]
        private class AuthCredsDto
        {
            public string accountCode;
            public string password;
            public string trainerName;
        }

        [Serializable]
        private class AuthResponseDto
        {
            public bool ok;
            public string error;
            public string token;
            public PlayerServerDto player;
        }

        [Serializable]
        private class StarterReqDto
        {
            public string accountCode;
            public string characterKey;
            public int starterPetId;
        }

        [Serializable]
        private class BattleStartReqDto
        {
            public string accountCode;
            public string mode;
            public int stageIndex;
        }

        [Serializable]
        private class BattleStartRespDto
        {
            public bool ok;
            public string battleId;
            public string mode;
            public string stageLabel;
            public BattleEnemyDto[] enemies;
        }

        [Serializable]
        private class BattleFinishReqDto
        {
            public string accountCode;
            public string battleId;
            public string mode;
            public string result;
            public int turns;
            public int capturedPetId;
        }

        [Serializable]
        private class QuestReqDto
        {
            public string accountCode;
            public int questId;
        }

        [Serializable]
        private class ShopBuyReqDto
        {
            public string accountCode;
            public string shopItemId;
            public int quantity;
        }

        [Serializable]
        private class GachaDrawReqDto
        {
            public string accountCode;
            public string tier;
            public int count;
        }

        [Serializable]
        private class ClaimRewardReqDto
        {
            public string accountCode;
            public string claimKey;
            public int gold;
            public int diamonds;
            public int stamina;
        }

        [Serializable]
        private class PlayerWrapperRespDto
        {
            public bool ok;
            public string error;
            public PlayerServerDto player;
        }

        private static void ApplyServerPlayerSnapshot(PlayerServerDto srv, bool syncStarterExact = false, bool notifyChanged = true, string rawJson = null)
        {
            if (srv == null) return;
            var p = AuthenticGameDataManager.Player;
            bool switchingAccount = !string.IsNullOrEmpty(srv.accountCode) &&
                                    !string.IsNullOrEmpty(p.accountCode) &&
                                    !string.Equals(p.accountCode, srv.accountCode, StringComparison.Ordinal);
            if (switchingAccount)
            {
                p.claimedKeys.Clear();
                p.ownedPetIds.Clear();
                p.bagCounts.Clear();
                p.unlockedTitles.Clear();
                QuestProgressEngine.ResetForAccountSwitch();
            }

            if (!string.IsNullOrEmpty(srv._id)) p.playerId = srv._id;
            if (!string.IsNullOrEmpty(srv.accountCode)) p.accountCode = srv.accountCode;
            if (!string.IsNullOrEmpty(srv.trainerName)) p.trainerName = srv.trainerName;
            if (srv.level > 0) p.level = srv.level;
            p.exp = srv.exp;
            if (srv.expMax > 0) p.expMax = srv.expMax;
            p.vipLevel = Mathf.Max(0, srv.vipLevel);
            p.diamonds = Mathf.Max(0, srv.diamonds);
            p.gold = Mathf.Max(0, srv.gold);
            p.stamina = Mathf.Max(0, srv.stamina);
            if (srv.maxStamina > 0) p.maxStamina = srv.maxStamina;
            p.arenaCoins = Mathf.Max(0, srv.arenaCoins);
            p.guildCoins = Mathf.Max(0, srv.guildCoins);
            p.flashCoins = Mathf.Max(0, srv.flashCoins);
            p.serverCombatPower = Mathf.Max(0, srv.combatPower);
            p.battleWins = Mathf.Max(0, srv.battleWins);
            p.battleLosses = Mathf.Max(0, srv.battleLosses);
            p.totalBattles = Mathf.Max(0, srv.totalBattles);
            p.pokedexCount = Mathf.Max(0, srv.pokedexCount);
            if (srv.signaturePokemon != null) p.signaturePokemon = srv.signaturePokemon;
            if (srv.activeMountName != null) p.activeMountName = srv.activeMountName;
            p.activeCompanionPetId = Mathf.Max(0, srv.activeCompanionPetId);
            if (!string.IsNullOrEmpty(srv.guildName)) p.guildName = srv.guildName;

            if (srv.unlockedTitles != null)
            {
                if (syncStarterExact) p.unlockedTitles.Clear();
                for (int i = 0; i < srv.unlockedTitles.Length; i++)
                    if (srv.unlockedTitles[i] > 0)
                        p.unlockedTitles.Add(srv.unlockedTitles[i]);
            }
            if (srv.equippedTitleId >= 0 && (syncStarterExact || srv.equippedTitleId > 0))
                p.equippedTitleId = srv.equippedTitleId;

            if (srv.claimedKeys != null)
            {
                if (syncStarterExact) p.claimedKeys.Clear();
                for (int i = 0; i < srv.claimedKeys.Length; i++)
                    if (!string.IsNullOrEmpty(srv.claimedKeys[i]))
                        p.claimedKeys.Add(srv.claimedKeys[i]);
            }
            if (srv.ownedPetIds != null)
            {
                if (syncStarterExact) p.ownedPetIds.Clear();
                for (int i = 0; i < srv.ownedPetIds.Length; i++)
                    if (srv.ownedPetIds[i] > 0)
                        p.ownedPetIds.Add(srv.ownedPetIds[i]);
            }
            if (!string.IsNullOrEmpty(rawJson))
            {
                ApplyBagCountsFromJson(rawJson, p.bagCounts, syncStarterExact);
            }
            if (srv.activeQuests != null || srv.completedQuestIds != null)
            {
                QuestProgressEngine.SyncFromServer(srv.activeQuests, srv.completedQuestIds);
            }
            if (syncStarterExact || srv.starterSelected)
            {
                PlayerPrefs.SetInt("PM_StarterSelected", srv.starterSelected ? 1 : 0);
                if (!string.IsNullOrEmpty(srv.selectedCharacterKey))
                    PlayerPrefs.SetString("PM_SelectedCharKey", srv.selectedCharacterKey);
                if (!string.IsNullOrEmpty(srv.selectedCharacterName))
                    PlayerPrefs.SetString("PM_SelectedCharName", srv.selectedCharacterName);
                if (srv.starterPetId > 0)
                    PlayerPrefs.SetInt("PM_StarterPetId", srv.starterPetId);
                PlayerPrefs.Save();
            }
            p.isServerConnected = true;
            if (notifyChanged)
                AuthenticGameDataManager.NotifyPlayerStateChanged();
        }

        private static void ApplyBagCountsFromJson(string rawJson, Dictionary<string, int> target, bool clearFirst)
        {
            if (string.IsNullOrEmpty(rawJson) || target == null) return;
            int searchFrom = rawJson.IndexOf("\"player\"", StringComparison.Ordinal);
            if (searchFrom < 0) searchFrom = 0;
            int marker = rawJson.IndexOf("\"bagCounts\"", searchFrom, StringComparison.Ordinal);
            if (marker < 0) return;
            int braceStart = rawJson.IndexOf('{', marker + 11);
            if (braceStart < 0) return;
            int braceEnd = rawJson.IndexOf('}', braceStart + 1);
            if (braceEnd < 0) return;

            if (clearFirst) target.Clear();
            string body = rawJson.Substring(braceStart + 1, braceEnd - braceStart - 1);
            int idx = 0;
            while (idx < body.Length)
            {
                int q1 = body.IndexOf('"', idx);
                if (q1 < 0) break;
                int q2 = body.IndexOf('"', q1 + 1);
                if (q2 < 0) break;
                string key = body.Substring(q1 + 1, q2 - q1 - 1);
                int colon = body.IndexOf(':', q2 + 1);
                if (colon < 0) break;
                int valStart = colon + 1;
                while (valStart < body.Length && char.IsWhiteSpace(body[valStart])) valStart++;
                int valEnd = valStart;
                while (valEnd < body.Length && (char.IsDigit(body[valEnd]) || body[valEnd] == '-')) valEnd++;
                if (valEnd > valStart && int.TryParse(body.Substring(valStart, valEnd - valStart), out int count) && !string.IsNullOrEmpty(key))
                {
                    if (count > 0) target[key] = count;
                    else target.Remove(key);
                }
                int comma = body.IndexOf(',', valEnd);
                if (comma < 0) break;
                idx = comma + 1;
            }
        }

        private string GetAuthToken() => PlayerPrefs.GetString("PM_Server_AuthToken", "");

        private void ApplyBearerHeader(UnityWebRequest req)
        {
            string tok = GetAuthToken();
            if (!string.IsNullOrEmpty(tok))
                req.SetRequestHeader("Authorization", "Bearer " + tok);
        }

        public void Register(string accountCode, string password, string trainerName, Action<bool, string> callback)
        {
            StartCoroutine(PostAuthCoroutine("/auth/register", new AuthCredsDto
            {
                accountCode = accountCode,
                password = password,
                trainerName = trainerName
            }, callback));
        }

        public void Login(string accountCode, string password, Action<bool, string> callback)
        {
            StartCoroutine(PostAuthCoroutine("/auth/login", new AuthCredsDto
            {
                accountCode = accountCode,
                password = password,
                trainerName = ""
            }, callback));
        }

        private IEnumerator PostAuthCoroutine(string route, AuthCredsDto payload, Action<bool, string> callback)
        {
            using var req = new UnityWebRequest($"{apiBaseUrl}{route}", "POST");
            req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload)));
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            req.timeout = 8;
            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success)
            {
                string serverErr = "";
                if (req.downloadHandler != null && !string.IsNullOrEmpty(req.downloadHandler.text))
                {
                    try
                    {
                        var errDto = JsonUtility.FromJson<AuthResponseDto>(req.downloadHandler.text);
                        if (errDto != null && !string.IsNullOrEmpty(errDto.error))
                            serverErr = errDto.error;
                    }
                    catch { }
                }
                callback?.Invoke(false, !string.IsNullOrEmpty(serverErr) ? serverErr : $"Network error: {req.error}");
                yield break;
            }
            AuthResponseDto resp = null;
            try { resp = JsonUtility.FromJson<AuthResponseDto>(req.downloadHandler.text); }
            catch (Exception ex)
            {
                callback?.Invoke(false, $"Invalid server response: {ex.Message}");
                yield break;
            }
            if (resp != null && resp.ok && !string.IsNullOrEmpty(resp.token))
            {
                string canonicalAcct = (resp.player != null && !string.IsNullOrEmpty(resp.player.accountCode))
                    ? resp.player.accountCode
                    : payload.accountCode;
                PlayerPrefs.SetString("PM_Server_AuthToken", resp.token);
                PlayerPrefs.SetString("PM_Server_AccountCode", canonicalAcct);
                PlayerPrefs.Save();
                ApplyServerPlayerSnapshot(resp.player, true, true, req.downloadHandler.text);
                StartCoroutine(BootstrapFromServerCoroutine());
                callback?.Invoke(true, "Authenticated successfully!");
            }
            else
            {
                callback?.Invoke(false, resp != null && !string.IsNullOrEmpty(resp.error) ? resp.error : "Authentication failed");
            }
        }

        public void SelectStarter(string characterKey, int starterPetId, Action<bool, string> callback)
        {
            var body = new StarterReqDto
            {
                accountCode = AuthenticGameDataManager.Player.accountCode,
                characterKey = characterKey,
                starterPetId = starterPetId
            };
            StartCoroutine(PostSimpleCoroutine("/auth/starter", JsonUtility.ToJson(body), callback));
        }

        public void StartBattleServer(string mode, int stageIndex, Action<bool, string, string, BattleEnemyDto[]> callback)
        {
            StartCoroutine(StartBattleCoroutine(mode, stageIndex, callback));
        }

        private IEnumerator StartBattleCoroutine(string mode, int stageIndex, Action<bool, string, string, BattleEnemyDto[]> callback)
        {
            var body = new BattleStartReqDto
            {
                accountCode = AuthenticGameDataManager.Player.accountCode,
                mode = mode,
                stageIndex = stageIndex
            };
            using var req = new UnityWebRequest($"{apiBaseUrl}/game/battle/start", "POST");
            req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonUtility.ToJson(body)));
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            ApplyBearerHeader(req);
            req.timeout = 6;
            yield return req.SendWebRequest();

            if (req.result != UnityWebRequest.Result.Success)
            {
                callback?.Invoke(false, "", "", null);
                yield break;
            }
            BattleStartRespDto resp = null;
            try { resp = JsonUtility.FromJson<BattleStartRespDto>(req.downloadHandler.text); }
            catch { resp = null; }
            if (resp != null && resp.ok)
                callback?.Invoke(true, resp.battleId, resp.stageLabel, resp.enemies);
            else
                callback?.Invoke(false, "", "", null);
        }

        public void FinishBattleServer(string battleId, string mode, string result, int turns, int capturedPetId, Action<bool, string> callback)
        {
            var body = new BattleFinishReqDto
            {
                accountCode = AuthenticGameDataManager.Player.accountCode,
                battleId = battleId,
                mode = mode,
                result = result,
                turns = turns,
                capturedPetId = capturedPetId
            };
            StartCoroutine(PostSimpleCoroutine("/game/battle/finish", JsonUtility.ToJson(body), callback));
        }

        public void BuyShopItemServer(string shopItemId, int quantity, Action<bool, string> callback)
        {
            var body = new ShopBuyReqDto
            {
                accountCode = AuthenticGameDataManager.Player.accountCode,
                shopItemId = shopItemId,
                quantity = quantity
            };
            StartCoroutine(PostSimpleCoroutine("/game/shop/buy", JsonUtility.ToJson(body), callback));
        }

        public void DrawGachaServer(string tier, int count, Action<bool, string> callback)
        {
            var body = new GachaDrawReqDto
            {
                accountCode = AuthenticGameDataManager.Player.accountCode,
                tier = tier,
                count = count
            };
            StartCoroutine(PostSimpleCoroutine("/game/gacha/draw", JsonUtility.ToJson(body), callback));
        }

        public void AcceptQuestServer(int questId, Action<bool, string> callback)
        {
            var body = new QuestReqDto { accountCode = AuthenticGameDataManager.Player.accountCode, questId = questId };
            StartCoroutine(PostSimpleCoroutine("/game/quest/accept", JsonUtility.ToJson(body), callback));
        }

        public void CompleteQuestServer(int questId, Action<bool, string> callback)
        {
            var body = new QuestReqDto { accountCode = AuthenticGameDataManager.Player.accountCode, questId = questId };
            StartCoroutine(PostSimpleCoroutine("/game/quest/complete", JsonUtility.ToJson(body), callback));
        }

        public void BuyStaminaServer(Action<bool, string> callback)
        {
            var body = new StarterReqDto { accountCode = AuthenticGameDataManager.Player.accountCode };
            StartCoroutine(PostSimpleCoroutine("/game/stamina/buy", JsonUtility.ToJson(body), callback));
        }

        public void ClaimRewardServer(string claimKey, int gold, int diamonds, int stamina, Action<bool, string> callback)
        {
            var body = new ClaimRewardReqDto
            {
                accountCode = AuthenticGameDataManager.Player.accountCode,
                claimKey = claimKey,
                gold = gold,
                diamonds = diamonds,
                stamina = stamina
            };
            StartCoroutine(PostSimpleCoroutine("/game/claim-reward", JsonUtility.ToJson(body), callback));
        }

        private IEnumerator PostSimpleCoroutine(string route, string jsonBody, Action<bool, string> callback)
        {
            using var req = new UnityWebRequest($"{apiBaseUrl}{route}", "POST");
            req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(jsonBody));
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            ApplyBearerHeader(req);
            req.timeout = 8;
            yield return req.SendWebRequest();

            if (req.result == UnityWebRequest.Result.Success)
            {
                try
                {
                    var wrap = JsonUtility.FromJson<PlayerWrapperRespDto>(req.downloadHandler.text);
                    if (wrap != null && wrap.ok && wrap.player != null)
                        ApplyServerPlayerSnapshot(wrap.player, true, true, req.downloadHandler.text);
                }
                catch { /* ignore non-player payloads */ }
                callback?.Invoke(true, req.downloadHandler.text);
            }
            else
            {
                string errText = req.downloadHandler != null && !string.IsNullOrEmpty(req.downloadHandler.text)
                    ? req.downloadHandler.text
                    : req.error;
                callback?.Invoke(false, errText);
            }
        }

        #endregion
    }
}
