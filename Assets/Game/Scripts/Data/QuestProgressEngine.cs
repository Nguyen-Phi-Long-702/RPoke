using System;
using System.Collections.Generic;
using PokeMaster.Battle;
using PokeMaster.Network;
using UnityEngine;

namespace PokeMaster.Data
{
    [Serializable]
    public class ActiveQuestState
    {
        public int questId;
        public string questName;
        public string status; // active, ready, completed
        public string triggerType = "battle_win"; // battle_win, capture, wild, story, trial, arena, boss
        public int progress;
        public int target;
    }

    [Serializable]
    internal class QuestSaveWrapper
    {
        public List<ActiveQuestState> active = new List<ActiveQuestState>();
        public List<int> completed = new List<int>();
    }

    /// <summary>
    /// Real Quest State Machine tracking Accept -> Objective Progress -> ReadyToClaim -> Completed.
    /// Automatically listens to BattleStageUI.OnBattleCompleted and syncs with GameServerClient.
    /// </summary>
    public static class QuestProgressEngine
    {
        private const string PrefKey = "PM_QuestProgress_v1";
        private static bool _initialized;

        public static readonly List<ActiveQuestState> ActiveQuests = new List<ActiveQuestState>();
        public static readonly HashSet<int> CompletedQuestIds = new HashSet<int>();
        public static event Action OnQuestStateChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            _initialized = false;
            ActiveQuests.Clear();
            CompletedQuestIds.Clear();
            OnQuestStateChanged = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void InitOnLoad()
        {
            EnsureInitialized();
        }

        public static void EnsureInitialized()
        {
            if (_initialized) return;
            _initialized = true;
            LoadLocal();
            BattleStageUI.OnBattleCompleted -= HandleBattleCompleted;
            BattleStageUI.OnBattleCompleted += HandleBattleCompleted;
        }

        public static bool IsCompleted(int questId)
        {
            EnsureInitialized();
            return CompletedQuestIds.Contains(questId);
        }

        public static ActiveQuestState GetActive(int questId)
        {
            EnsureInitialized();
            for (int i = 0; i < ActiveQuests.Count; i++)
                if (ActiveQuests[i].questId == questId) return ActiveQuests[i];
            return null;
        }

        public static string GetStatus(int questId)
        {
            EnsureInitialized();
            if (CompletedQuestIds.Contains(questId)) return "completed";
            var a = GetActive(questId);
            return a != null ? a.status : "available";
        }

        public static void ResetForAccountSwitch()
        {
            EnsureInitialized();
            ActiveQuests.Clear();
            CompletedQuestIds.Clear();
            PlayerPrefs.DeleteKey(PrefKey);
            OnQuestStateChanged?.Invoke();
        }

        public static void SyncFromServer(ActiveQuestState[] active, int[] completed)
        {
            EnsureInitialized();
            ActiveQuests.Clear();
            CompletedQuestIds.Clear();
            if (active != null)
            {
                for (int i = 0; i < active.Length; i++)
                    if (active[i] != null && active[i].questId > 0)
                        ActiveQuests.Add(active[i]);
            }
            if (completed != null)
            {
                for (int i = 0; i < completed.Length; i++)
                    if (completed[i] > 0)
                        CompletedQuestIds.Add(completed[i]);
            }
            SaveLocal();
            OnQuestStateChanged?.Invoke();
        }

        public static bool AcceptQuest(StoryQuestDto q)
        {
            EnsureInitialized();
            if (q == null || CompletedQuestIds.Contains(q.id) || GetActive(q.id) != null)
                return false;

            string goalText = $"{q.goalDesc ?? ""} {q.questDesc ?? ""}".ToLowerInvariant();
            string trigger = (goalText.Contains("catch") || goalText.Contains("capture")) ? "capture" : "battle_win";

            ActiveQuests.Add(new ActiveQuestState
            {
                questId = q.id,
                questName = string.IsNullOrEmpty(q.questName) ? $"Quest #{q.id}" : q.questName,
                status = "active",
                triggerType = trigger,
                progress = 0,
                target = 1,
            });
            SaveLocal();
            OnQuestStateChanged?.Invoke();

            if (GameServerClient.Instance != null)
                GameServerClient.Instance.AcceptQuestServer(q.id, null);

            return true;
        }

        public static void RecordProgress(string triggerType, int amount = 1)
        {
            EnsureInitialized();
            string trig = string.IsNullOrEmpty(triggerType) ? "battle_win" : triggerType;
            bool changed = false;
            for (int i = 0; i < ActiveQuests.Count; i++)
            {
                var q = ActiveQuests[i];
                if (q.status != "active") continue;
                string qt = string.IsNullOrEmpty(q.triggerType) ? "battle_win" : q.triggerType;
                if (!string.Equals(qt, trig, StringComparison.OrdinalIgnoreCase) &&
                    !(qt == "battle_win" && trig == "battle_win"))
                    continue;

                int tgt = Mathf.Max(1, q.target);
                q.progress = Mathf.Min(tgt, q.progress + Mathf.Max(1, amount));
                if (q.progress >= tgt)
                    q.status = "ready";
                changed = true;
            }
            if (changed)
            {
                SaveLocal();
                OnQuestStateChanged?.Invoke();
            }
        }

        public static bool CompleteAndClaimQuest(StoryQuestDto q, out string rewardSummary)
        {
            rewardSummary = "";
            EnsureInitialized();
            if (q == null || CompletedQuestIds.Contains(q.id)) return false;

            var active = GetActive(q.id);
            if (active == null)
            {
                AcceptQuest(q);
                rewardSummary = "Quest accepted! Complete the objective to claim rewards.";
                return false;
            }
            if (active.status != "ready" && active.progress < Mathf.Max(1, active.target))
            {
                rewardSummary = $"Objective in progress ({active.progress}/{Mathf.Max(1, active.target)}).";
                return false;
            }

            int gainGold = Mathf.Max(0, q.gold);
            int gainDia = Mathf.Max(0, q.rmb);
            int gainExp = Mathf.Max(0, q.exp);

            var p = AuthenticGameDataManager.Player;
            if (!p.isServerConnected)
            {
                p.gold += gainGold;
                p.diamonds += gainDia;
                p.exp += gainExp;
                p.expMax = Mathf.Max(200, p.expMax);
                int guard = 0;
                while (p.level < 200 && p.exp >= p.expMax && guard++ < 200)
                {
                    p.exp -= p.expMax;
                    p.level++;
                    p.expMax = 200 + p.level * 80;
                    p.maxStamina += 2;
                    p.stamina = Mathf.Max(p.stamina, Mathf.Min(p.maxStamina + 500, p.stamina + 15));
                }
            }
            string claimKey = $"quest_{q.id}";
            bool hadClaimKey = p.claimedKeys.Contains(claimKey);
            p.claimedKeys.Add(claimKey);

            ActiveQuests.Remove(active);
            CompletedQuestIds.Add(q.id);
            SaveLocal();

            rewardSummary = $"+{gainGold:N0} Gold, +{gainDia} Diamonds, +{gainExp} EXP";
            AuthenticGameDataManager.NotifyPlayerStateChanged();
            OnQuestStateChanged?.Invoke();

            if (p.isServerConnected && GameServerClient.Instance != null)
            {
                var rollbackActive = active;
                int rollbackQuestId = q.id;
                GameServerClient.Instance.CompleteQuestServer(q.id, (ok, err) =>
                {
                    if (!ok)
                    {
                        CompletedQuestIds.Remove(rollbackQuestId);
                        if (!hadClaimKey) p.claimedKeys.Remove(claimKey);
                        if (GetActive(rollbackQuestId) == null) ActiveQuests.Add(rollbackActive);
                        SaveLocal();
                        AuthenticGameDataManager.NotifyPlayerStateChanged();
                        OnQuestStateChanged?.Invoke();
                    }
                });
            }

            return true;
        }

        private static void HandleBattleCompleted(string mode, string result, int capturedPetId)
        {
            if (result != "win") return;
            RecordProgress("battle_win", 1);
            if (capturedPetId > 0)
                RecordProgress("capture", 1);
            if (!string.IsNullOrEmpty(mode) && mode != "battle_win" && mode != "capture")
                RecordProgress(mode, 1);
        }

        private static void SaveLocal()
        {
            var wrap = new QuestSaveWrapper
            {
                active = new List<ActiveQuestState>(ActiveQuests),
                completed = new List<int>(CompletedQuestIds),
            };
            PlayerPrefs.SetString(PrefKey, JsonUtility.ToJson(wrap));
            PlayerPrefs.Save();
        }

        private static void LoadLocal()
        {
            ActiveQuests.Clear();
            CompletedQuestIds.Clear();
            string raw = PlayerPrefs.GetString(PrefKey, "");
            if (string.IsNullOrEmpty(raw)) return;
            try
            {
                var wrap = JsonUtility.FromJson<QuestSaveWrapper>(raw);
                if (wrap != null)
                {
                    if (wrap.active != null) ActiveQuests.AddRange(wrap.active);
                    if (wrap.completed != null)
                    {
                        for (int i = 0; i < wrap.completed.Count; i++)
                            CompletedQuestIds.Add(wrap.completed[i]);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[QuestProgressEngine] Could not load local quests: " + ex.Message);
            }
        }
    }
}
