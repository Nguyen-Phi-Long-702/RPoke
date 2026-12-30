using System;
using System.Collections.Generic;
using PokeMaster.Data;
using UnityEngine;

namespace PokeMaster.Battle
{
    public enum BattleStatusEffect
    {
        None = 0,
        Burn = 1,
        Poison = 2,
        Paralysis = 3,
        Freeze = 4
    }

    [Serializable]
    public class BattleMove
    {
        public int skillId;
        public string name;
        public string element;
        public bool isSpecial;
        public int power;
        public int rageCost; // 0 = normal skill, 100 = ultimate
        public int healPercent;
        public BattleStatusEffect inflictStatus;
        public float statusChance;
    }

    [Serializable]
    public class BattleUnit
    {
        public int petId;
        public string name;
        public string rarity;
        public string iconKey;
        public int level;
        public string[] elements;

        public int maxHp;
        public int currentHp;
        public int patk;
        public int pdef;
        public int spatk;
        public int spdef;
        public int speed;
        public int rage; // 0..100

        public BattleStatusEffect status;
        public int statusTurns;
        public bool isPlayer;
        public List<BattleMove> moves = new List<BattleMove>();

        public bool IsAlive => currentHp > 0;
        public float HpRatio => maxHp > 0 ? Mathf.Clamp01((float)currentHp / maxHp) : 0f;
    }

    public class BattleActionOutcome
    {
        public BattleUnit actor;
        public BattleUnit target;
        public BattleMove move;
        public int damage;
        public int healed;
        public bool isCrit;
        public bool skippedTurn;
        public float effectiveness = 1f;
        public BattleStatusEffect appliedStatus;
        public string logMessage;
    }

    /// <summary>
    /// Pure C# Turn-Based Combat Engine supporting real stats, STAB, 18-type effectiveness,
    /// critical hits, status effects, rage ultimates, smart AI, and wild Pokemon capture math.
    /// </summary>
    public class TurnBasedBattleEngine
    {
        public string BattleId { get; set; } = "";
        public string Mode { get; private set; } = "wild"; // wild, story, trial, arena, boss
        public string StageLabel { get; private set; } = "Wild Encounter";
        public int TurnCount { get; private set; } = 1;
        public bool IsFinished { get; private set; }
        public string Result { get; private set; } = ""; // win, lose, flee
        public int CapturedPetId { get; private set; }

        public List<BattleUnit> PlayerTeam { get; } = new List<BattleUnit>();
        public List<BattleUnit> EnemyTeam { get; } = new List<BattleUnit>();

        public int ActivePlayerIndex { get; private set; }
        public int ActiveEnemyIndex { get; private set; }

        public BattleUnit ActivePlayer =>
            ActivePlayerIndex >= 0 && ActivePlayerIndex < PlayerTeam.Count ? PlayerTeam[ActivePlayerIndex] : null;
        public BattleUnit ActiveEnemy =>
            ActiveEnemyIndex >= 0 && ActiveEnemyIndex < EnemyTeam.Count ? EnemyTeam[ActiveEnemyIndex] : null;

        public bool CanCapture => string.Equals(Mode, "wild", StringComparison.OrdinalIgnoreCase);

        public void Initialize(string mode, string stageLabel, List<BattleUnit> playerUnits, List<BattleUnit> enemyUnits)
        {
            Mode = string.IsNullOrEmpty(mode) ? "wild" : mode.ToLowerInvariant();
            StageLabel = string.IsNullOrEmpty(stageLabel) ? "Battle" : stageLabel;
            TurnCount = 1;
            IsFinished = false;
            Result = "";
            CapturedPetId = 0;

            PlayerTeam.Clear();
            EnemyTeam.Clear();
            if (playerUnits != null) PlayerTeam.AddRange(playerUnits);
            if (enemyUnits != null) EnemyTeam.AddRange(enemyUnits);

            ActivePlayerIndex = FindFirstAlive(PlayerTeam);
            ActiveEnemyIndex = FindFirstAlive(EnemyTeam);
        }

        [Serializable]
        private class PdxElemRow { public int petId; public string[] elements; }
        [Serializable]
        private class PdxElemRoot { public PdxElemRow[] monsters; }

        private static Dictionary<int, string[]> _petElementsCache;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetElementCache()
        {
            _petElementsCache = null;
        }

        private static string[] LookupPokedexElements(int petId)
        {
            if (_petElementsCache == null)
            {
                _petElementsCache = new Dictionary<int, string[]>();
                var ta = Resources.Load<TextAsset>("Pokedex/pokedex_database");
                if (ta != null && !string.IsNullOrEmpty(ta.text))
                {
                    try
                    {
                        var root = JsonUtility.FromJson<PdxElemRoot>(ta.text);
                        if (root != null && root.monsters != null)
                        {
                            for (int i = 0; i < root.monsters.Length; i++)
                            {
                                var m = root.monsters[i];
                                if (m != null && m.petId > 0 && m.elements != null && m.elements.Length > 0)
                                    _petElementsCache[m.petId] = m.elements;
                            }
                        }
                    }
                    catch { /* fallback gracefully */ }
                }
            }
            if (_petElementsCache.TryGetValue(petId, out var els) && els != null && els.Length > 0)
                return els;
            return null;
        }

        public static BattleUnit BuildUnitFromOwned(OwnedMonsterSlot slot)
        {
            AuthenticGameDataManager.EnsureInitialized();
            int lvl = Mathf.Max(1, slot.level);
            string[] elements = LookupPokedexElements(slot.petId) ?? new[] { "ENormal" };
            var nat = slot.natureId > 0 ? AuthenticGameDataManager.GetNature(slot.natureId) : null;
            float mAtk = (nat != null && nat.atk > 0.1f) ? nat.atk : 1f;
            float mDef = (nat != null && nat.def > 0.1f) ? nat.def : 1f;
            float mSpatk = (nat != null && nat.spatk > 0.1f) ? nat.spatk : 1f;
            float mSpdef = (nat != null && nat.spdef > 0.1f) ? nat.spdef : 1f;
            float mSpd = (nat != null && nat.spd > 0.1f) ? nat.spd : 1f;

            int maxHp = Mathf.Max(80, slot.baseHp * 2 + lvl * 16 + slot.stars * 28);
            var unit = new BattleUnit
            {
                petId = slot.petId,
                name = string.IsNullOrEmpty(slot.name) ? "Pokemon" : slot.name,
                rarity = string.IsNullOrEmpty(slot.rarity) ? "B" : slot.rarity,
                iconKey = slot.iconKey ?? "",
                level = lvl,
                elements = elements,
                maxHp = maxHp,
                currentHp = maxHp,
                patk = Mathf.Max(20, Mathf.RoundToInt((slot.baseAtk + lvl * 3.8f + slot.stars * 9) * mAtk)),
                pdef = Mathf.Max(15, Mathf.RoundToInt((slot.baseDef + lvl * 2.8f + slot.stars * 7) * mDef)),
                spatk = Mathf.Max(20, Mathf.RoundToInt((slot.baseSpatk + lvl * 3.8f + slot.stars * 9) * mSpatk)),
                spdef = Mathf.Max(15, Mathf.RoundToInt((slot.baseSpdef + lvl * 2.8f + slot.stars * 7) * mSpdef)),
                speed = Mathf.Max(15, Mathf.RoundToInt((slot.baseSpd + lvl * 1.6f) * mSpd)),
                rage = 25,
                isPlayer = true,
            };

            AttachMovesForUnit(unit, slot.petId);
            return unit;
        }

        public static BattleUnit BuildWildEnemy(int petId, string name, string rarity, int level, string[] elements,
            int hp, int patk, int pdef, int spatk, int spdef, int speed, string iconKey = "")
        {
            AuthenticGameDataManager.EnsureInitialized();
            if (string.IsNullOrEmpty(iconKey))
            {
                var sk = AuthenticGameDataManager.GetPetSkillSet(petId);
                if (sk != null && !string.IsNullOrEmpty(sk.iconKey)) iconKey = sk.iconKey;
            }
            var unit = new BattleUnit
            {
                petId = petId,
                name = string.IsNullOrEmpty(name) ? "Wild Pokemon" : name,
                rarity = string.IsNullOrEmpty(rarity) ? "B" : rarity,
                iconKey = iconKey ?? "",
                level = Mathf.Max(1, level),
                elements = elements != null && elements.Length > 0 ? elements : new[] { "ENormal" },
                maxHp = Mathf.Max(60, hp),
                currentHp = Mathf.Max(60, hp),
                patk = Mathf.Max(15, patk),
                pdef = Mathf.Max(12, pdef),
                spatk = Mathf.Max(15, spatk),
                spdef = Mathf.Max(12, spdef),
                speed = Mathf.Max(12, speed),
                rage = 0,
                isPlayer = false,
            };
            AttachMovesForUnit(unit, petId);
            return unit;
        }

        private static void AttachMovesForUnit(BattleUnit unit, int petId)
        {
            unit.moves.Clear();
            AuthenticGameDataManager.EnsureInitialized();
            var skillSet = AuthenticGameDataManager.GetPetSkillSet(petId);
            if (skillSet != null && skillSet.moves != null)
            {
                bool hasRealElements = unit.elements != null && unit.elements.Length > 0 &&
                    !(unit.elements.Length == 1 && ElementEffectiveness.Normalize(unit.elements[0]) == "ENormal");

                for (int i = 0; i < skillSet.moves.Length && unit.moves.Count < 3; i++)
                {
                    var mv = skillSet.moves[i];
                    if (mv == null || string.IsNullOrEmpty(mv.name)) continue;
                    // Skip passive / aura / attribute-only abilities and zero-power non-damaging skills
                    string st = mv.skillType ?? "";
                    if (st == "EShowAttr" || st == "EPassive" || st == "ECondition" || st == "EHalo" || mv.power <= 0)
                        continue;

                    string elem = ElementEffectiveness.Normalize(mv.element);
                    string desc = mv.desc ?? "";
                    bool isSpec = desc.IndexOf("SP.ATK", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  (desc.IndexOf("Physical", StringComparison.OrdinalIgnoreCase) < 0 && unit.spatk > unit.patk);
                    unit.moves.Add(new BattleMove
                    {
                        skillId = mv.skillId,
                        name = mv.name,
                        element = elem,
                        isSpecial = isSpec,
                        power = Mathf.Clamp(mv.power, 45, 130),
                        rageCost = 0,
                        inflictStatus = InferStatus(elem),
                        statusChance = elem == "ENormal" ? 0f : 0.18f,
                    });
                    if (!hasRealElements && elem != "ENormal")
                    {
                        unit.elements = new[] { elem };
                        hasRealElements = true;
                    }
                }
            }

            string primaryElem = unit.elements != null && unit.elements.Length > 0 ? ElementEffectiveness.Normalize(unit.elements[0]) : "ENormal";
            if (unit.moves.Count < 1)
                unit.moves.Add(new BattleMove { name = "Tackle", element = "ENormal", isSpecial = false, power = 50 });
            if (unit.moves.Count < 2)
                unit.moves.Add(new BattleMove { name = ElementEffectiveness.GetDisplayName(primaryElem) + " Strike", element = primaryElem, isSpecial = true, power = 72, inflictStatus = InferStatus(primaryElem), statusChance = 0.2f });
            if (unit.moves.Count < 3)
                unit.moves.Add(new BattleMove { name = "Recover", element = "ENormal", isSpecial = true, power = 0, healPercent = 28 });

            // Always give a Rage Ultimate slot (4th skill)
            unit.moves.Add(new BattleMove
            {
                name = ElementEffectiveness.GetDisplayName(primaryElem) + " Burst!",
                element = primaryElem,
                isSpecial = unit.spatk >= unit.patk,
                power = 128,
                rageCost = 100,
                inflictStatus = InferStatus(primaryElem),
                statusChance = 0.45f,
            });
        }

        private static BattleStatusEffect InferStatus(string elem)
        {
            switch (ElementEffectiveness.Normalize(elem))
            {
                case "EFire": return BattleStatusEffect.Burn;
                case "EPoison": return BattleStatusEffect.Poison;
                case "EElectric": return BattleStatusEffect.Paralysis;
                case "EIce": return BattleStatusEffect.Freeze;
                default: return BattleStatusEffect.None;
            }
        }

        public bool SwitchPlayerUnit(int index)
        {
            if (index < 0 || index >= PlayerTeam.Count || !PlayerTeam[index].IsAlive || index == ActivePlayerIndex)
                return false;
            ActivePlayerIndex = index;
            return true;
        }

        public BattleActionOutcome ExecuteMove(BattleUnit actor, BattleUnit target, BattleMove move)
        {
            var outcome = new BattleActionOutcome
            {
                actor = actor,
                target = target,
                move = move,
            };

            if (actor == null || !actor.IsAlive || target == null || move == null)
            {
                outcome.skippedTurn = true;
                return outcome;
            }

            // Status check before acting
            if (actor.status == BattleStatusEffect.Freeze)
            {
                actor.statusTurns--;
                if (actor.statusTurns <= 0)
                    actor.status = BattleStatusEffect.None;
                else
                {
                    outcome.skippedTurn = true;
                    outcome.logMessage = $"{actor.name} is frozen solid and can't move!";
                    return outcome;
                }
            }
            if (actor.status == BattleStatusEffect.Paralysis)
            {
                actor.statusTurns--;
                if (actor.statusTurns <= 0)
                    actor.status = BattleStatusEffect.None;
                else if (UnityEngine.Random.value < 0.25f)
                {
                    outcome.skippedTurn = true;
                    outcome.logMessage = $"{actor.name} is paralyzed and can't move!";
                    return outcome;
                }
            }

            // Rage spend / gain
            if (move.rageCost > 0)
                actor.rage = Mathf.Max(0, actor.rage - move.rageCost);
            else
                actor.rage = Mathf.Min(100, actor.rage + 28);

            // Healing move
            if (move.healPercent > 0 && move.power <= 0)
            {
                int prevHp = actor.currentHp;
                int heal = Mathf.Max(15, Mathf.RoundToInt(actor.maxHp * (move.healPercent / 100f)));
                actor.currentHp = Mathf.Min(actor.maxHp, actor.currentHp + heal);
                int actualHeal = actor.currentHp - prevHp;
                outcome.healed = actualHeal;
                outcome.logMessage = actualHeal > 0
                    ? $"{actor.name} used {move.name} and restored +{actualHeal} HP!"
                    : $"{actor.name} used {move.name}, but HP is already full!";
                return outcome;
            }

            // Damage formula
            float atkStat = move.isSpecial ? actor.spatk : actor.patk;
            float defStat = move.isSpecial ? target.spdef : target.pdef;
            if (actor.status == BattleStatusEffect.Burn && !move.isSpecial)
                atkStat *= 0.8f;

            float stab = HasElement(actor, move.element) ? 1.2f : 1f;
            float eff = ElementEffectiveness.GetMultiplier(move.element, target.elements);
            bool crit = eff > 0f && UnityEngine.Random.value < (move.rageCost > 0 ? 0.25f : 0.12f);
            float variance = UnityEngine.Random.Range(0.90f, 1.10f);

            float rawDmg = (((2f * actor.level / 5f + 2f) * move.power * (atkStat / Mathf.Max(10f, defStat))) / 4.2f + 12f)
                           * stab * eff * (crit ? 1.5f : 1f) * variance;
            int dmg = eff <= 0.01f ? 0 : Mathf.Max(1, Mathf.RoundToInt(rawDmg));

            target.currentHp = Mathf.Max(0, target.currentHp - dmg);
            target.rage = Mathf.Min(100, target.rage + 14);

            outcome.damage = dmg;
            outcome.isCrit = crit;
            outcome.effectiveness = eff;

            if (dmg > 0 && target.IsAlive && target.status == BattleStatusEffect.None && move.inflictStatus != BattleStatusEffect.None && UnityEngine.Random.value < move.statusChance)
            {
                target.status = move.inflictStatus;
                target.statusTurns = 2;
                outcome.appliedStatus = move.inflictStatus;
            }

            string effText = ElementEffectiveness.GetBadgeText(eff);
            string statusNote = outcome.appliedStatus != BattleStatusEffect.None
                ? $" {target.name} is afflicted with {outcome.appliedStatus}!"
                : "";
            outcome.logMessage = $"{actor.name} used {move.name}! " +
                                 (dmg == 0 ? "No effect!" : $"{dmg} DMG" + (crit ? " (CRIT!)" : "") + (!string.IsNullOrEmpty(effText) ? $" — {effText}" : "")) +
                                 statusNote;
            return outcome;
        }

        public string ApplyEndOfTurnStatus(BattleUnit unit)
        {
            if (unit == null || !unit.IsAlive || unit.status == BattleStatusEffect.None) return "";
            if (unit.status == BattleStatusEffect.Burn || unit.status == BattleStatusEffect.Poison)
            {
                int tick = Mathf.Max(5, Mathf.RoundToInt(unit.maxHp * 0.08f));
                unit.currentHp = Mathf.Max(0, unit.currentHp - tick);
                unit.statusTurns--;
                string label = unit.status == BattleStatusEffect.Burn ? "burn" : "poison";
                if (unit.statusTurns <= 0) unit.status = BattleStatusEffect.None;
                return $"{unit.name} took {tick} damage from {label}!";
            }
            return "";
        }

        public BattleMove ChooseEnemyMove(BattleUnit enemy, BattleUnit player)
        {
            if (enemy == null || enemy.moves.Count == 0) return null;
            if (player == null) return enemy.moves[0];
            // Use ultimate when rage is full
            for (int i = 0; i < enemy.moves.Count; i++)
            {
                if (enemy.moves[i].rageCost > 0 && enemy.rage >= enemy.moves[i].rageCost)
                    return enemy.moves[i];
            }
            // Heal if low HP and has Recover
            if (enemy.HpRatio < 0.35f)
            {
                for (int i = 0; i < enemy.moves.Count; i++)
                {
                    if (enemy.moves[i].healPercent > 0 && UnityEngine.Random.value < 0.6f)
                        return enemy.moves[i];
                }
            }
            // Pick highest-effectiveness affordable move (never fall back to a rage-locked Ultimate)
            BattleMove best = null;
            float bestScore = -1f;
            for (int i = 0; i < enemy.moves.Count; i++)
            {
                var mv = enemy.moves[i];
                if (mv == null || mv.rageCost > enemy.rage) continue;
                if (mv.power <= 0)
                {
                    if (best == null) best = mv;
                    continue;
                }
                float eff = ElementEffectiveness.GetMultiplier(mv.element, player.elements);
                float score = mv.power * eff * UnityEngine.Random.Range(0.85f, 1.25f);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = mv;
                }
            }
            if (best == null)
            {
                for (int i = 0; i < enemy.moves.Count; i++)
                    if (enemy.moves[i] != null && enemy.moves[i].rageCost <= enemy.rage) { best = enemy.moves[i]; break; }
            }
            return best ?? enemy.moves[0];
        }

        public bool TryCaptureWild(out float chance)
        {
            chance = 0f;
            var enemy = ActiveEnemy;
            if (!CanCapture || enemy == null || !enemy.IsAlive) return false;

            float hpFactor = 1f - enemy.HpRatio;
            float statusBonus = enemy.status != BattleStatusEffect.None ? 0.18f : 0f;
            chance = Mathf.Clamp(0.18f + hpFactor * 0.68f + statusBonus, 0.15f, 0.92f);
            if (UnityEngine.Random.value <= chance)
            {
                CapturedPetId = enemy.petId;
                enemy.currentHp = 0;
                IsFinished = true;
                Result = "win";
                return true;
            }
            return false;
        }

        public void AdvanceTurnAndCheckState()
        {
            if (ActiveEnemy == null || !ActiveEnemy.IsAlive)
            {
                int nextE = FindFirstAlive(EnemyTeam);
                if (nextE >= 0) ActiveEnemyIndex = nextE;
                else
                {
                    IsFinished = true;
                    Result = "win";
                    return;
                }
            }
            if (ActivePlayer == null || !ActivePlayer.IsAlive)
            {
                int nextP = FindFirstAlive(PlayerTeam);
                if (nextP >= 0) ActivePlayerIndex = nextP;
                else
                {
                    IsFinished = true;
                    Result = "lose";
                    return;
                }
            }
            TurnCount++;
        }

        public void ForceFlee()
        {
            IsFinished = true;
            Result = "flee";
        }

        private static bool HasElement(BattleUnit unit, string elem)
        {
            if (unit.elements == null) return false;
            string norm = ElementEffectiveness.Normalize(elem);
            for (int i = 0; i < unit.elements.Length; i++)
                if (ElementEffectiveness.Normalize(unit.elements[i]) == norm) return true;
            return false;
        }

        private static int FindFirstAlive(List<BattleUnit> list)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null && list[i].IsAlive) return i;
            return -1;
        }
    }
}
