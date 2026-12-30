using System;
using System.Collections;
using System.Collections.Generic;
using PokeMaster.Data;
using PokeMaster.Network;
using UnityEngine;
using UnityEngine.UI;

namespace PokeMaster.Battle
{
    /// <summary>
    /// Full-featured Turn-Based Battle Arena UI overlay for PokéMaster.
    /// Auto-bootstraps via RuntimeInitializeOnLoadMethod so any scene or button can invoke
    /// BattleStageUI.Instance.StartBattle(mode, stageIndex, stageLabel).
    /// Supports real skills, 18-type effectiveness, status effects, team switching,
    /// wild capture, auto-battle, speed 1x/2x, animations, and server-authoritative rewards.
    /// </summary>
    public class BattleStageUI : MonoBehaviour
    {
        public static BattleStageUI Instance { get; private set; }
        public static event Action<string, string, int> OnBattleCompleted; // mode, result, capturedPetId

        private TurnBasedBattleEngine _engine;
        private Canvas _canvas;
        private GameObject _root;
        private Font _font;

        private Text _txtHeader;
        private Text _txtTurn;
        private Text _txtLog;

        // Player side
        private Image _playerSprite;
        private Text _txtPlayerName;
        private Text _txtPlayerMeta;
        private Image _playerHpFill;
        private Text _txtPlayerHp;
        private Image _playerRageFill;
        private Text _txtPlayerStatus;
        private Vector2 _playerBasePos;

        // Enemy side
        private Image _enemySprite;
        private Text _txtEnemyName;
        private Text _txtEnemyMeta;
        private Image _enemyHpFill;
        private Text _txtEnemyHp;
        private Text _txtEnemyStatus;
        private Vector2 _enemyBasePos;

        // Controls
        private readonly List<Button> _skillButtons = new List<Button>();
        private readonly List<Text> _skillLabels = new List<Text>();
        private Button _btnCatch;
        private Button _btnAuto;
        private Text _txtAuto;
        private Button _btnSpeed;
        private Text _txtSpeed;
        private Button _btnFlee;
        private RectTransform _switchBar;
        private readonly List<Button> _switchButtons = new List<Button>();
        private readonly List<Text> _switchLabels = new List<Text>();
        private readonly List<Image> _switchBgs = new List<Image>();
        private RectTransform _floatLayer;

        // Result overlay
        private GameObject _resultOverlay;
        private Text _txtResultTitle;
        private Text _txtResultBody;

        private bool _busy;
        private bool _autoBattle;
        private float _battleSpeed = 1f;
        private bool _waitingForServer;
        private bool _firstActionTaken;
        private int _battleGeneration;
        private Texture2D _whiteFillTex;
        private Sprite _whiteFillSprite;

        [Serializable]
        private class BattleFinishRewardsDto { public int gold; public int diamonds; public int exp; public int capturedPetId; }
        [Serializable]
        private class BattleFinishRespDto { public bool ok; public bool leveledUp; public BattleFinishRewardsDto rewards; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            Instance = null;
            OnBattleCompleted = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            if (Instance != null) return;
            var go = new GameObject("PokeMaster_BattleStageUI");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<BattleStageUI>();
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
            _whiteFillTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _whiteFillTex.SetPixel(0, 0, Color.white);
            _whiteFillTex.Apply();
            _whiteFillSprite = Sprite.Create(_whiteFillTex, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f));
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            BuildUI();
            _root.SetActive(false);
        }

        private void OnDestroy()
        {
            if (_whiteFillSprite != null) Destroy(_whiteFillSprite);
            if (_whiteFillTex != null) Destroy(_whiteFillTex);
            if (Instance == this) Instance = null;
        }

        public bool IsBattleOpen => _root != null && _root.activeSelf;

        public void StartBattle(string mode = "wild", int stageIndex = 1, string stageLabel = "")
        {
            if (_root.activeSelf) return;
            AuthenticGameDataManager.EnsureInitialized();

            var playerUnits = BuildPlayerUnits();
            if (playerUnits.Count == 0)
            {
                Debug.LogWarning("[Battle] No Pokemon available on player team.");
                return;
            }

            // Build local fallback enemy immediately so battle works offline with zero lag
            var fallbackEnemies = BuildLocalFallbackEnemies(mode, stageIndex);
            string label = string.IsNullOrEmpty(stageLabel) ? FormatModeLabel(mode, stageIndex) : stageLabel;

            _engine = new TurnBasedBattleEngine();
            _engine.Initialize(mode, label, playerUnits, fallbackEnemies);
            _battleGeneration++;
            int gen = _battleGeneration;
            _busy = false;
            _firstActionTaken = false;
            ClearFloatLayer();
            _resultOverlay.SetActive(false);
            _root.SetActive(true);
            SetInteractable(true);
            RefreshAllUI();
            SetLog($"A battle begins: {label}!");

            // Ask server to create authoritative battle session (non-blocking, nonce-guarded against stale responses)
            if (GameServerClient.Instance != null)
            {
                _waitingForServer = true;
                GameServerClient.Instance.StartBattleServer(mode, stageIndex, (ok, battleId, serverLabel, enemyDtos) =>
                {
                    if (gen != _battleGeneration) return;
                    _waitingForServer = false;
                    if (ok && !string.IsNullOrEmpty(battleId) && _engine != null && !_engine.IsFinished)
                    {
                        _engine.BattleId = battleId;
                        if (!_firstActionTaken && !_busy && _engine.TurnCount == 1 && enemyDtos != null && enemyDtos.Length > 0)
                        {
                            var srvEnemies = new List<BattleUnit>();
                            for (int i = 0; i < enemyDtos.Length; i++)
                            {
                                var e = enemyDtos[i];
                                srvEnemies.Add(TurnBasedBattleEngine.BuildWildEnemy(
                                    e.petId, e.name, e.rarity, e.level, e.elements,
                                    e.hp, e.patk, e.pdef, e.spatk, e.spdef, e.speed, e.iconKey));
                            }
                            _engine.Initialize(mode, string.IsNullOrEmpty(serverLabel) ? label : serverLabel, playerUnits, srvEnemies);
                            _engine.BattleId = battleId;
                            RefreshAllUI();
                            SetLog($"Synced battle session #{battleId} — {serverLabel}!");
                        }
                    }
                });
            }
        }

        private List<BattleUnit> BuildPlayerUnits()
        {
            var result = new List<BattleUnit>();
            var p = AuthenticGameDataManager.Player;
            if (p.team != null && p.team.Count > 0)
            {
                for (int i = 0; i < p.team.Count && i < 6; i++)
                    result.Add(TurnBasedBattleEngine.BuildUnitFromOwned(p.team[i]));
            }
            else
            {
                var sk = AuthenticGameDataManager.GetPetSkillSet(20461);
                result.Add(TurnBasedBattleEngine.BuildUnitFromOwned(new OwnedMonsterSlot
                {
                    petId = 20461,
                    name = "Charmander",
                    rarity = "B",
                    iconKey = sk != null ? sk.iconKey ?? "" : "",
                    level = Mathf.Max(5, p.level),
                    stars = 3,
                    baseHp = 70,
                    baseAtk = 72,
                    baseDef = 58,
                    baseSpatk = 98,
                    baseSpdef = 64,
                    baseSpd = 82,
                }));
            }
            return result;
        }

        private List<BattleUnit> BuildLocalFallbackEnemies(string mode, int stageIndex)
        {
            var p = AuthenticGameDataManager.Player;
            int lvl = Mathf.Max(5, p.level);
            float scale = mode == "boss" ? 1.45f : mode == "trial" ? 1.25f : mode == "story" ? 1.05f : 0.85f;
            int count = mode == "arena" ? 3 : (mode == "story" ? Mathf.Min(3, 1 + stageIndex / 5) : 1);

            var pool = new (int id, string name, string rarity, string elem)[]
            {
                (20451, "Bulbasaur", "B", "EGrass"),
                (20461, "Charmander", "B", "EFire"),
                (20471, "Squirtle", "B", "EWater"),
                (20412, "Pikachu", "A", "EElectric"),
                (22802, "Arbok", "S", "EPoison"),
                (21213, "Pidgeot", "S", "EFly"),
                (22274, "Ninetales", "S", "EFire"),
                (22343, "Nidoking", "S", "EOverground"),
                (20473, "Blastoise", "S", "EWater"),
                (20463, "Charizard", "S", "EFire"),
            };

            var enemies = new List<BattleUnit>();
            for (int i = 0; i < count; i++)
            {
                var pick = pool[UnityEngine.Random.Range(0, pool.Length)];
                int eLvl = Mathf.Max(3, Mathf.RoundToInt(lvl * (mode == "boss" ? 1.1f : 0.92f + i * 0.04f)));
                enemies.Add(TurnBasedBattleEngine.BuildWildEnemy(
                    pick.id,
                    pick.name,
                    pick.rarity,
                    eLvl,
                    new[] { pick.elem },
                    Mathf.RoundToInt((78 + eLvl * 14) * scale),
                    Mathf.RoundToInt((68 + eLvl * 3.1f) * scale),
                    Mathf.RoundToInt((62 + eLvl * 2.4f) * scale),
                    Mathf.RoundToInt((70 + eLvl * 3.1f) * scale),
                    Mathf.RoundToInt((62 + eLvl * 2.4f) * scale),
                    Mathf.RoundToInt(70 + eLvl * 1.4f)));
            }
            return enemies;
        }

        private void OnSkillClicked(int idx)
        {
            if (_busy || _engine == null || _engine.IsFinished) return;
            var actor = _engine.ActivePlayer;
            if (actor == null || idx < 0 || idx >= actor.moves.Count) return;
            var move = actor.moves[idx];
            if (move.rageCost > actor.rage)
            {
                SetLog($"Need {move.rageCost} Rage to use {move.name}!");
                return;
            }
            _firstActionTaken = true;
            StartCoroutine(ResolveRoundCoroutine(move));
        }

        private void ClearFloatLayer()
        {
            if (_floatLayer == null) return;
            for (int i = _floatLayer.childCount - 1; i >= 0; i--)
                Destroy(_floatLayer.GetChild(i).gameObject);
        }

        private void OnCatchClicked()
        {
            if (_busy || _engine == null || _engine.IsFinished || !_engine.CanCapture) return;
            if (_waitingForServer)
            {
                SetLog("Syncing wild encounter with server, please wait a moment...");
                return;
            }
            _firstActionTaken = true;
            StartCoroutine(ResolveCaptureCoroutine());
        }

        private void OnFleeClicked()
        {
            if (_busy || _engine == null || _engine.IsFinished) return;
            if (_waitingForServer)
            {
                SetLog("Connecting to battle server, please wait a moment...");
                return;
            }
            _engine.ForceFlee();
            FinishBattleAndShowResult();
        }

        private void OnSwitchPokemon(int idx)
        {
            if (_busy || _engine == null || _engine.IsFinished) return;
            if (_engine.SwitchPlayerUnit(idx))
            {
                RefreshAllUI();
                SetLog($"Go, {_engine.ActivePlayer.name}!");
            }
        }

        private void Update()
        {
            if (_root != null && _root.activeSelf && _autoBattle && !_busy && !_waitingForServer && _engine != null && !_engine.IsFinished)
            {
                var p = _engine.ActivePlayer;
                var e = _engine.ActiveEnemy;
                if (p != null && e != null && p.IsAlive && e.IsAlive && p.moves.Count > 0)
                {
                    BattleMove pick = _engine.ChooseEnemyMove(p, e);
                    if (pick != null)
                    {
                        _firstActionTaken = true;
                        StartCoroutine(ResolveRoundCoroutine(pick));
                    }
                }
            }
        }

        private IEnumerator ResolveCaptureCoroutine()
        {
            _busy = true;
            SetInteractable(false);
            var enemy = _engine.ActiveEnemy;
            bool caught = _engine.TryCaptureWild(out float chance);
            SetLog($"Throwing Poké Ball at {enemy.name} ({Mathf.RoundToInt(chance * 100)}% chance)...");
            yield return ShakeRect(_enemySprite.rectTransform, 0.35f / _battleSpeed, 14f, _enemyBasePos);

            if (caught)
            {
                SpawnFloatingText(_enemySprite.rectTransform.anchoredPosition + new Vector2(0f, 60f), "CAUGHT!", new Color(0.45f, 1f, 0.55f));
                SetLog($"Gotcha! {enemy.name} was caught!");
                yield return new WaitForSeconds(0.55f / _battleSpeed);
                FinishBattleAndShowResult();
            }
            else
            {
                SpawnFloatingText(_enemySprite.rectTransform.anchoredPosition + new Vector2(0f, 60f), "ESCAPED!", new Color(1f, 0.85f, 0.35f));
                SetLog($"{enemy.name} broke free!");
                yield return new WaitForSeconds(0.4f / _battleSpeed);
                yield return RunEnemyAction();
                _engine.AdvanceTurnAndCheckState();
                RefreshAllUI();
                if (_engine.IsFinished) FinishBattleAndShowResult();
            }
            _busy = false;
            SetInteractable(!_engine.IsFinished);
        }

        private IEnumerator ResolveRoundCoroutine(BattleMove playerMove)
        {
            _busy = true;
            SetInteractable(false);

            var player = _engine.ActivePlayer;
            var enemy = _engine.ActiveEnemy;
            var enemyMove = _engine.ChooseEnemyMove(enemy, player);

            bool playerFirst = player.speed >= enemy.speed;
            if (playerFirst)
            {
                yield return ExecuteAndAnimate(player, enemy, playerMove, true);
                if (enemy.IsAlive) yield return ExecuteAndAnimate(enemy, player, enemyMove, false);
            }
            else
            {
                yield return ExecuteAndAnimate(enemy, player, enemyMove, false);
                if (player.IsAlive) yield return ExecuteAndAnimate(player, enemy, playerMove, true);
            }

            // End-of-turn status ticks
            string pTick = _engine.ApplyEndOfTurnStatus(player);
            if (!string.IsNullOrEmpty(pTick)) { SetLog(pTick); RefreshAllUI(); yield return new WaitForSeconds(0.35f / _battleSpeed); }
            string eTick = _engine.ApplyEndOfTurnStatus(enemy);
            if (!string.IsNullOrEmpty(eTick)) { SetLog(eTick); RefreshAllUI(); yield return new WaitForSeconds(0.35f / _battleSpeed); }

            _engine.AdvanceTurnAndCheckState();
            RefreshAllUI();

            if (_engine.IsFinished)
                FinishBattleAndShowResult();

            _busy = false;
            SetInteractable(!_engine.IsFinished);
        }

        private IEnumerator RunEnemyAction()
        {
            var player = _engine.ActivePlayer;
            var enemy = _engine.ActiveEnemy;
            var enemyMove = _engine.ChooseEnemyMove(enemy, player);
            yield return ExecuteAndAnimate(enemy, player, enemyMove, false);
        }

        private IEnumerator ExecuteAndAnimate(BattleUnit actor, BattleUnit target, BattleMove move, bool isPlayerActor)
        {
            var outcome = _engine.ExecuteMove(actor, target, move);
            SetLog(outcome.logMessage);

            var actorRt = isPlayerActor ? _playerSprite.rectTransform : _enemySprite.rectTransform;
            var targetRt = isPlayerActor ? _enemySprite.rectTransform : _playerSprite.rectTransform;
            var actorBase = isPlayerActor ? _playerBasePos : _enemyBasePos;
            float dir = isPlayerActor ? 1f : -1f;

            if (!outcome.skippedTurn && outcome.healed <= 0)
            {
                // Lunge forward
                float t = 0f;
                float dur = 0.14f / _battleSpeed;
                while (t < dur)
                {
                    t += Time.deltaTime;
                    float p = Mathf.Clamp01(t / dur);
                    actorRt.anchoredPosition = actorBase + new Vector2(dir * Mathf.Sin(p * Mathf.PI) * 75f, 0f);
                    yield return null;
                }
                actorRt.anchoredPosition = actorBase;

                string badge = ElementEffectiveness.GetBadgeText(outcome.effectiveness);
                string dmgLabel = outcome.damage == 0
                    ? "IMMUNE"
                    : $"-{outcome.damage}" + (outcome.isCrit ? " CRIT!" : "") + (badge == "SUPER EFFECTIVE!" ? "\nSUPER!" : "");
                Color col = outcome.isCrit ? new Color(1f, 0.85f, 0.2f) : (outcome.effectiveness >= 1.99f ? new Color(1f, 0.5f, 0.2f) : Color.white);
                SpawnFloatingText(targetRt.anchoredPosition + new Vector2(0f, 65f), dmgLabel, col);
                yield return ShakeRect(targetRt, 0.22f / _battleSpeed, 12f, isPlayerActor ? _enemyBasePos : _playerBasePos);
            }
            else if (outcome.healed > 0)
            {
                SpawnFloatingText(actorRt.anchoredPosition + new Vector2(0f, 65f), $"+{outcome.healed} HP", new Color(0.45f, 1f, 0.55f));
            }

            RefreshAllUI();
            yield return new WaitForSeconds(0.32f / _battleSpeed);
        }

        private static bool ApplyLocalExp(PlayerSessionState p, int gainExp)
        {
            if (p == null || gainExp <= 0) return false;
            bool leveled = false;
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
                leveled = true;
            }
            return leveled;
        }

        private void FinishBattleAndShowResult()
        {
            _autoBattle = false;
            string res = _engine.Result;
            int captured = _engine.CapturedPetId;

            var p = AuthenticGameDataManager.Player;
            int gainGold = 0;
            int gainDia = 0;
            int gainExp = 0;
            bool leveledUp = false;

            if (res == "win")
            {
                float mult = _engine.Mode == "boss" ? 3f : _engine.Mode == "trial" ? 2f : _engine.Mode == "arena" ? 1.8f : _engine.Mode == "story" ? 1.5f : 1f;
                gainGold = Mathf.RoundToInt((1500 + p.level * 120) * mult);
                gainDia = _engine.Mode == "boss" ? 120 : _engine.Mode == "trial" ? 60 : _engine.Mode == "arena" ? 50 : _engine.Mode == "story" ? 40 : 15;
                gainExp = Mathf.RoundToInt((120 + p.level * 15) * mult);
                if (!p.isServerConnected || string.IsNullOrEmpty(_engine.BattleId))
                {
                    p.gold += gainGold;
                    p.diamonds += gainDia;
                    if (_engine.Mode == "arena") p.arenaCoins += 60;
                    leveledUp = ApplyLocalExp(p, gainExp);
                    if (captured > 0 && !p.ownedPetIds.Contains(captured))
                        p.ownedPetIds.Add(captured);
                    AuthenticGameDataManager.NotifyPlayerStateChanged();
                }
            }
            else if (res == "lose" && (!p.isServerConnected || string.IsNullOrEmpty(_engine.BattleId)))
            {
                gainExp = 25;
                leveledUp = ApplyLocalExp(p, gainExp);
                AuthenticGameDataManager.NotifyPlayerStateChanged();
            }

            _resultOverlay.SetActive(true);
            _txtResultTitle.text = res == "win" ? (captured > 0 ? "VICTORY & CAPTURED!" : "VICTORY!") : (res == "flee" ? "ESCAPED" : "DEFEAT");
            _txtResultTitle.color = res == "win" ? new Color(1f, 0.88f, 0.30f) : (res == "flee" ? new Color(0.75f, 0.85f, 1f) : new Color(1f, 0.42f, 0.42f));
            _txtResultBody.text = res == "win"
                ? $"Turns: {_engine.TurnCount}\nGold: +{gainGold:N0}\nDiamonds: +{gainDia}\nEXP: +{gainExp}" +
                  (leveledUp ? $"\n\nLEVEL UP! -> Lv.{p.level}" : "") +
                  (captured > 0 ? $"\nCaught Pokémon ID: #{captured}" : "")
                : (res == "flee" ? "You safely retreated from battle." : $"Turns: {_engine.TurnCount}\nEXP: +25\nTrain your team and try again!");

            OnBattleCompleted?.Invoke(_engine.Mode, res, captured);

            if (GameServerClient.Instance != null && !string.IsNullOrEmpty(_engine.BattleId))
            {
                int turnSnap = _engine.TurnCount;
                int gen = _battleGeneration;
                GameServerClient.Instance.FinishBattleServer(_engine.BattleId, _engine.Mode, res, turnSnap, captured, (ok, serverMsg) =>
                {
                    if (!ok) return;
                    if (gen == _battleGeneration && _resultOverlay != null && _resultOverlay.activeSelf && !string.IsNullOrEmpty(serverMsg))
                    {
                        try
                        {
                            var resp = JsonUtility.FromJson<BattleFinishRespDto>(serverMsg);
                            if (resp != null && resp.ok && resp.rewards != null && res == "win")
                            {
                                var rw = resp.rewards;
                                _txtResultBody.text =
                                    $"Turns: {turnSnap}\nGold: +{rw.gold:N0}\nDiamonds: +{rw.diamonds}\nEXP: +{rw.exp}" +
                                    (resp.leveledUp ? $"\n\nLEVEL UP! -> Lv.{AuthenticGameDataManager.Player.level}" : "") +
                                    (rw.capturedPetId > 0 ? $"\nCaught Pokémon ID: #{rw.capturedPetId}" : "");
                            }
                        }
                        catch { }
                    }
                    AuthenticGameDataManager.NotifyPlayerStateChanged();
                });
            }
        }

        private void RefreshAllUI()
        {
            if (_engine == null) return;
            _txtHeader.text = _engine.StageLabel;
            _txtTurn.text = $"TURN {_engine.TurnCount}";

            var p = _engine.ActivePlayer;
            var e = _engine.ActiveEnemy;

            if (p != null)
            {
                _txtPlayerName.text = $"{p.name}  Lv.{p.level}";
                _txtPlayerMeta.text = $"{p.rarity}  •  {ElementEffectiveness.GetDisplayName(p.elements != null && p.elements.Length > 0 ? p.elements[0] : "ENormal")}";
                _playerHpFill.fillAmount = p.HpRatio;
                _playerHpFill.color = p.HpRatio > 0.5f ? new Color(0.28f, 0.88f, 0.42f) : (p.HpRatio > 0.25f ? new Color(0.96f, 0.78f, 0.22f) : new Color(0.94f, 0.30f, 0.28f));
                _txtPlayerHp.text = $"{p.currentHp} / {p.maxHp}";
                _playerRageFill.fillAmount = Mathf.Clamp01(p.rage / 100f);
                _txtPlayerStatus.text = FormatStatus(p.status);
                var sp = AuthenticGameDataManager.GetSprite(p.iconKey);
                _playerSprite.sprite = sp;
                _playerSprite.color = sp != null ? Color.white : ElementEffectiveness.GetColor(p.elements != null && p.elements.Length > 0 ? p.elements[0] : "ENormal");

                for (int i = 0; i < _skillButtons.Count; i++)
                {
                    if (i < p.moves.Count)
                    {
                        var mv = p.moves[i];
                        _skillButtons[i].gameObject.SetActive(true);
                        var bg = _skillButtons[i].GetComponent<Image>();
                        bg.color = mv.rageCost > 0 && p.rage < mv.rageCost
                            ? new Color(0.24f, 0.26f, 0.32f, 0.9f)
                            : ElementEffectiveness.GetColor(mv.element) * new Color(0.85f, 0.85f, 0.85f, 1f);
                        string cost = mv.rageCost > 0 ? $"\n[ULT {p.rage}/{mv.rageCost}]" : (mv.healPercent > 0 ? $"\n[HEAL {mv.healPercent}%]" : $"\n[PWR {mv.power}]");
                        _skillLabels[i].text = $"{mv.name}{cost}";
                    }
                    else
                    {
                        _skillButtons[i].gameObject.SetActive(false);
                    }
                }
            }

            if (e != null)
            {
                _txtEnemyName.text = $"{e.name}  Lv.{e.level}";
                _txtEnemyMeta.text = $"{e.rarity}  •  {ElementEffectiveness.GetDisplayName(e.elements != null && e.elements.Length > 0 ? e.elements[0] : "ENormal")}";
                _enemyHpFill.fillAmount = e.HpRatio;
                _enemyHpFill.color = e.HpRatio > 0.5f ? new Color(0.95f, 0.36f, 0.30f) : new Color(0.98f, 0.62f, 0.20f);
                _txtEnemyHp.text = $"{e.currentHp} / {e.maxHp}";
                _txtEnemyStatus.text = FormatStatus(e.status);
                var sp = AuthenticGameDataManager.GetSprite(e.iconKey);
                _enemySprite.sprite = sp;
                _enemySprite.color = sp != null ? Color.white : ElementEffectiveness.GetColor(e.elements != null && e.elements.Length > 0 ? e.elements[0] : "ENormal");
            }

            _btnCatch.gameObject.SetActive(_engine.CanCapture);
            _txtAuto.text = _autoBattle ? "AUTO: ON" : "AUTO: OFF";
            _txtSpeed.text = _battleSpeed > 1.5f ? "2x" : "1x";
            RebuildSwitchBar();
        }

        private void RebuildSwitchBar()
        {
            for (int i = 0; i < _switchButtons.Count; i++)
            {
                if (_engine != null && i < _engine.PlayerTeam.Count)
                {
                    var u = _engine.PlayerTeam[i];
                    _switchButtons[i].gameObject.SetActive(true);
                    _switchLabels[i].text = $"{u.name}\n{u.currentHp}/{u.maxHp}";
                    _switchBgs[i].color = i == _engine.ActivePlayerIndex
                        ? new Color(0.18f, 0.62f, 0.92f)
                        : (u.IsAlive ? new Color(0.16f, 0.24f, 0.36f) : new Color(0.28f, 0.14f, 0.14f));
                    _switchButtons[i].interactable = u.IsAlive && i != _engine.ActivePlayerIndex && !_busy;
                }
                else
                {
                    _switchButtons[i].gameObject.SetActive(false);
                }
            }
        }

        private void SetInteractable(bool enabled)
        {
            var activeP = _engine != null ? _engine.ActivePlayer : null;
            for (int i = 0; i < _skillButtons.Count; i++)
            {
                bool canUse = enabled;
                if (enabled && activeP != null && i < activeP.moves.Count && activeP.moves[i].rageCost > activeP.rage)
                    canUse = false;
                _skillButtons[i].interactable = canUse;
            }
            if (_btnCatch != null) _btnCatch.interactable = enabled && _engine != null && _engine.CanCapture;
            if (_btnFlee != null) _btnFlee.interactable = enabled;
        }

        private void SetLog(string msg)
        {
            if (_txtLog != null) _txtLog.text = msg;
        }

        private void SpawnFloatingText(Vector2 anchoredPos, string text, Color color)
        {
            var go = new GameObject("DmgText");
            go.transform.SetParent(_floatLayer, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = new Vector2(260f, 80f);
            var t = go.AddComponent<Text>();
            t.font = _font;
            t.text = text;
            t.fontSize = 26;
            t.fontStyle = FontStyle.Bold;
            t.alignment = TextAnchor.MiddleCenter;
            t.color = color;
            var sh = go.AddComponent<Shadow>();
            sh.effectColor = Color.black;
            sh.effectDistance = new Vector2(2f, -2f);
            StartCoroutine(AnimateFloatUp(rt, t, anchoredPos));
        }

        private IEnumerator AnimateFloatUp(RectTransform rt, Text t, Vector2 start)
        {
            float elapsed = 0f;
            float dur = 0.75f / _battleSpeed;
            while (elapsed < dur && rt != null)
            {
                elapsed += Time.deltaTime;
                float p = Mathf.Clamp01(elapsed / dur);
                rt.anchoredPosition = start + new Vector2(0f, p * 70f);
                var c = t.color;
                c.a = 1f - p;
                t.color = c;
                yield return null;
            }
            if (rt != null) Destroy(rt.gameObject);
        }

        private IEnumerator ShakeRect(RectTransform rt, float duration, float strength, Vector2? basePos = null)
        {
            if (rt == null) yield break;
            Vector2 orig = basePos ?? rt.anchoredPosition;
            float t = 0f;
            while (t < duration && rt != null)
            {
                t += Time.deltaTime;
                rt.anchoredPosition = orig + new Vector2(UnityEngine.Random.Range(-strength, strength), UnityEngine.Random.Range(-strength * 0.4f, strength * 0.4f));
                yield return null;
            }
            if (rt != null) rt.anchoredPosition = orig;
        }

        private static string FormatStatus(BattleStatusEffect st)
        {
            switch (st)
            {
                case BattleStatusEffect.Burn: return "BURN";
                case BattleStatusEffect.Poison: return "PSN";
                case BattleStatusEffect.Paralysis: return "PAR";
                case BattleStatusEffect.Freeze: return "FRZ";
                default: return "";
            }
        }

        private static string FormatModeLabel(string mode, int stageIndex)
        {
            switch (mode)
            {
                case "story": return $"Story Chapter {stageIndex}";
                case "trial": return $"Trial Stage {stageIndex}";
                case "arena": return $"Arena Challenger #{stageIndex}";
                case "boss": return $"Legend Boss #{stageIndex}";
                default: return "Wild Pokémon Encounter";
            }
        }

        private void BuildUI()
        {
            _canvas = gameObject.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 120;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            gameObject.AddComponent<GraphicRaycaster>();

            _root = CreateRect("BattleRoot", transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero).gameObject;
            var bg = _root.AddComponent<Image>();
            bg.color = new Color(0.05f, 0.09f, 0.17f, 0.98f);

            // Top Header
            var topBar = CreateRect("TopBar", _root.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -80f), Vector2.zero);
            topBar.gameObject.AddComponent<Image>().color = new Color(0.08f, 0.14f, 0.26f, 0.95f);
            _txtHeader = CreateText(topBar, "Battle Arena", 30, FontStyle.Bold, TextAnchor.MiddleLeft, new Color(1f, 0.90f, 0.42f));
            Stretch(_txtHeader.rectTransform, 32f, 0f, -400f, 0f);
            _txtTurn = CreateText(topBar, "TURN 1", 26, FontStyle.Bold, TextAnchor.MiddleRight, new Color(0.45f, 0.88f, 1f));
            Stretch(_txtTurn.rectTransform, 400f, 0f, -32f, 0f);

            // Arena Stage
            var stage = CreateRect("ArenaStage", _root.transform, new Vector2(0.04f, 0.30f), new Vector2(0.96f, 0.90f), Vector2.zero, Vector2.zero);
            stage.gameObject.AddComponent<Image>().color = new Color(0.09f, 0.16f, 0.25f, 0.92f);

            // Enemy Card (top-right)
            var eCard = CreateRect("EnemyCard", stage, new Vector2(0.56f, 0.66f), new Vector2(0.97f, 0.95f), Vector2.zero, Vector2.zero);
            eCard.gameObject.AddComponent<Image>().color = new Color(0.07f, 0.10f, 0.18f, 0.92f);
            _txtEnemyName = CreateText(eCard, "Enemy Lv.10", 24, FontStyle.Bold, TextAnchor.MiddleLeft, Color.white);
            Stretch(_txtEnemyName.rectTransform, 20f, 70f, -120f, -8f);
            _txtEnemyStatus = CreateText(eCard, "", 18, FontStyle.Bold, TextAnchor.MiddleRight, new Color(1f, 0.55f, 0.35f));
            Stretch(_txtEnemyStatus.rectTransform, 300f, 70f, -18f, -8f);
            _txtEnemyMeta = CreateText(eCard, "S • Fire", 18, FontStyle.Normal, TextAnchor.MiddleLeft, new Color(0.75f, 0.85f, 0.98f));
            Stretch(_txtEnemyMeta.rectTransform, 20f, 44f, -20f, -38f);
            _enemyHpFill = CreateBar(eCard, new Vector2(20f, 20f), new Vector2(-20f, 40f), new Color(0.95f, 0.36f, 0.30f));
            _txtEnemyHp = CreateText(eCard, "100 / 100", 16, FontStyle.Bold, TextAnchor.MiddleRight, Color.white);
            Stretch(_txtEnemyHp.rectTransform, 20f, 16f, -22f, -44f);

            // Enemy Sprite
            var eSpRt = CreateRect("EnemySprite", stage, new Vector2(0.74f, 0.44f), new Vector2(0.74f, 0.44f), new Vector2(-120f, -120f), new Vector2(120f, 120f));
            _enemySprite = eSpRt.gameObject.AddComponent<Image>();
            _enemySprite.preserveAspect = true;
            _enemyBasePos = eSpRt.anchoredPosition;

            // Player Sprite
            var pSpRt = CreateRect("PlayerSprite", stage, new Vector2(0.26f, 0.44f), new Vector2(0.26f, 0.44f), new Vector2(-130f, -130f), new Vector2(130f, 130f));
            _playerSprite = pSpRt.gameObject.AddComponent<Image>();
            _playerSprite.preserveAspect = true;
            _playerBasePos = pSpRt.anchoredPosition;

            // Player Card (bottom-left)
            var pCard = CreateRect("PlayerCard", stage, new Vector2(0.03f, 0.05f), new Vector2(0.46f, 0.36f), Vector2.zero, Vector2.zero);
            pCard.gameObject.AddComponent<Image>().color = new Color(0.07f, 0.10f, 0.18f, 0.92f);
            _txtPlayerName = CreateText(pCard, "Player Lv.30", 24, FontStyle.Bold, TextAnchor.MiddleLeft, Color.white);
            Stretch(_txtPlayerName.rectTransform, 20f, 82f, -120f, -8f);
            _txtPlayerStatus = CreateText(pCard, "", 18, FontStyle.Bold, TextAnchor.MiddleRight, new Color(1f, 0.55f, 0.35f));
            Stretch(_txtPlayerStatus.rectTransform, 300f, 82f, -18f, -8f);
            _txtPlayerMeta = CreateText(pCard, "S • Fire", 18, FontStyle.Normal, TextAnchor.MiddleLeft, new Color(0.75f, 0.85f, 0.98f));
            Stretch(_txtPlayerMeta.rectTransform, 20f, 56f, -20f, -38f);
            _playerHpFill = CreateBar(pCard, new Vector2(20f, 34f), new Vector2(-20f, 54f), new Color(0.28f, 0.88f, 0.42f));
            _txtPlayerHp = CreateText(pCard, "100 / 100", 16, FontStyle.Bold, TextAnchor.MiddleRight, Color.white);
            Stretch(_txtPlayerHp.rectTransform, 20f, 30f, -22f, -58f);
            _playerRageFill = CreateBar(pCard, new Vector2(20f, 12f), new Vector2(-20f, 24f), new Color(1f, 0.78f, 0.18f));

            // Floating Damage Layer
            _floatLayer = CreateRect("FloatLayer", stage, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            // Battle Log Bar
            var logBar = CreateRect("LogBar", _root.transform, new Vector2(0.04f, 0.22f), new Vector2(0.96f, 0.285f), Vector2.zero, Vector2.zero);
            logBar.gameObject.AddComponent<Image>().color = new Color(0.04f, 0.08f, 0.14f, 0.95f);
            _txtLog = CreateText(logBar, "Ready!", 22, FontStyle.Normal, TextAnchor.MiddleCenter, new Color(0.92f, 0.96f, 1f));
            Stretch(_txtLog.rectTransform, 20f, 0f, -20f, 0f);

            // Bottom Control Panel
            var bottom = CreateRect("BottomControls", _root.transform, new Vector2(0.04f, 0.02f), new Vector2(0.96f, 0.21f), Vector2.zero, Vector2.zero);
            var skillRow = CreateRect("SkillRow", bottom, new Vector2(0f, 0.34f), new Vector2(0.72f, 1f), Vector2.zero, Vector2.zero);
            var hlg = skillRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 14f;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = true;
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var btn = CreateButton(skillRow, $"Skill {i + 1}", new Color(0.22f, 0.45f, 0.75f), 20, () => OnSkillClicked(idx));
                _skillButtons.Add(btn);
                _skillLabels.Add(btn.GetComponentInChildren<Text>());
            }

            // Right utility column (Catch, Auto, Speed, Flee)
            var utilRow = CreateRect("UtilRow", bottom, new Vector2(0.74f, 0.34f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero);
            var grid = utilRow.gameObject.AddComponent<GridLayoutGroup>();
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 2;
            grid.cellSize = new Vector2(215f, 58f);
            grid.spacing = new Vector2(10f, 10f);

            _btnCatch = CreateButton(utilRow, "CATCH BALL", new Color(0.88f, 0.28f, 0.24f), 18, OnCatchClicked);
            _btnAuto = CreateButton(utilRow, "AUTO: OFF", new Color(0.20f, 0.52f, 0.42f), 18, () => { _autoBattle = !_autoBattle; RefreshAllUI(); });
            _txtAuto = _btnAuto.GetComponentInChildren<Text>();
            _btnSpeed = CreateButton(utilRow, "1x", new Color(0.32f, 0.38f, 0.56f), 18, () => { _battleSpeed = _battleSpeed > 1.5f ? 1f : 2f; RefreshAllUI(); });
            _txtSpeed = _btnSpeed.GetComponentInChildren<Text>();
            _btnFlee = CreateButton(utilRow, "FLEE", new Color(0.38f, 0.30f, 0.32f), 18, OnFleeClicked);

            // Switch Team Bar (pooled 6 slots — zero per-turn Instantiate/Destroy GC churn)
            _switchBar = CreateRect("SwitchBar", bottom, new Vector2(0f, 0f), new Vector2(1f, 0.28f), Vector2.zero, Vector2.zero);
            var sHlg = _switchBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            sHlg.spacing = 10f;
            sHlg.childControlWidth = false;
            sHlg.childControlHeight = false;
            sHlg.childAlignment = TextAnchor.MiddleLeft;
            for (int i = 0; i < 6; i++)
            {
                int slotIdx = i;
                var swBtn = CreateButton(_switchBar, "-", new Color(0.16f, 0.24f, 0.36f), 13, () => OnSwitchPokemon(slotIdx));
                swBtn.GetComponent<RectTransform>().sizeDelta = new Vector2(148f, 48f);
                _switchButtons.Add(swBtn);
                _switchLabels.Add(swBtn.GetComponentInChildren<Text>());
                _switchBgs.Add(swBtn.GetComponent<Image>());
                swBtn.gameObject.SetActive(false);
            }

            // Result Overlay
            _resultOverlay = CreateRect("ResultOverlay", _root.transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero).gameObject;
            _resultOverlay.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.72f);
            var card = CreateRect("ResultCard", _resultOverlay.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-340f, -220f), new Vector2(340f, 220f));
            card.gameObject.AddComponent<Image>().color = new Color(0.08f, 0.14f, 0.24f, 0.98f);
            _txtResultTitle = CreateText(card, "VICTORY!", 42, FontStyle.Bold, TextAnchor.MiddleCenter, new Color(1f, 0.88f, 0.30f));
            Stretch(_txtResultTitle.rectTransform, 20f, 320f, -20f, -24f);
            _txtResultBody = CreateText(card, "", 24, FontStyle.Normal, TextAnchor.MiddleCenter, Color.white);
            Stretch(_txtResultBody.rectTransform, 30f, 110f, -30f, -100f);
            var closeBtn = CreateButton(card, "CONTINUE", new Color(0.20f, 0.65f, 0.92f), 22, () =>
            {
                ClearFloatLayer();
                _resultOverlay.SetActive(false);
                _root.SetActive(false);
            });
            var crt = closeBtn.GetComponent<RectTransform>();
            crt.anchorMin = new Vector2(0.5f, 0f);
            crt.anchorMax = new Vector2(0.5f, 0f);
            crt.pivot = new Vector2(0.5f, 0f);
            crt.anchoredPosition = new Vector2(0f, 26f);
            crt.sizeDelta = new Vector2(260f, 62f);
            _resultOverlay.SetActive(false);
        }

        private Image CreateBar(Transform parent, Vector2 offsetMin, Vector2 offsetMax, Color fillColor)
        {
            var bg = CreateRect("BarBg", parent, new Vector2(0f, 0f), new Vector2(1f, 0f), offsetMin, offsetMax);
            bg.gameObject.AddComponent<Image>().color = new Color(0.04f, 0.06f, 0.10f, 0.95f);
            var fill = CreateRect("BarFill", bg, Vector2.zero, Vector2.one, new Vector2(2f, 2f), new Vector2(-2f, -2f));
            var img = fill.gameObject.AddComponent<Image>();
            img.sprite = _whiteFillSprite;
            img.color = fillColor;
            img.type = Image.Type.Filled;
            img.fillMethod = Image.FillMethod.Horizontal;
            img.fillAmount = 1f;
            return img;
        }

        private Button CreateButton(Transform parent, string label, Color color, int fontSize, Action onClick)
        {
            var go = new GameObject("Btn_" + label.Replace(" ", ""));
            go.transform.SetParent(parent, false);
            go.AddComponent<RectTransform>();
            var img = go.AddComponent<Image>();
            img.color = color;
            var btn = go.AddComponent<Button>();
            btn.onClick.AddListener(() => onClick?.Invoke());
            var txt = CreateText(go.transform, label, fontSize, FontStyle.Bold, TextAnchor.MiddleCenter, Color.white);
            Stretch(txt.rectTransform, 6f, 4f, -6f, -4f);
            return btn;
        }

        private Text CreateText(Transform parent, string content, int size, FontStyle style, TextAnchor align, Color color)
        {
            var go = new GameObject("Txt");
            go.transform.SetParent(parent, false);
            go.AddComponent<RectTransform>();
            var t = go.AddComponent<Text>();
            t.font = _font;
            t.text = content;
            t.fontSize = size;
            t.fontStyle = style;
            t.alignment = align;
            t.color = color;
            t.supportRichText = true;
            return t;
        }

        private static RectTransform CreateRect(string name, Transform parent, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = oMin;
            rt.offsetMax = oMax;
            return rt;
        }

        private static void Stretch(RectTransform rt, float left, float bottom, float right, float top)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(right, top);
        }
    }
}
