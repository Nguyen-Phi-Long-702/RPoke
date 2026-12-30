using PokeMaster.Battle;
using PokeMaster.Data;
using PokeMaster.UI;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace PokeMaster.Player
{
    /// <summary>
    /// Overworld Companion Pokemon follower + quick gameplay hotkeys (B = Wild Battle, L = Account/Starter).
    /// Smoothly follows the active PlayerMapController across city scenes using a camera-facing sprite
    /// with gentle bobbing and an elemental aura ring.
    /// </summary>
    public class CompanionFollowerController : MonoBehaviour
    {
        public static CompanionFollowerController Instance { get; private set; }

        private Transform _playerTransform;
        private Camera _mainCam;
        private GameObject _companionRoot;
        private SpriteRenderer _spriteRenderer;
        private Renderer _auraRenderer;
        private Material _auraMaterial;
        private Vector3 _velocity;
        private float _bobPhase;
        private float _nextPlayerSearchTime;
        private int _currentPetId = -1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            Instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            if (Instance != null) return;
            var go = new GameObject("PokeMaster_CompanionFollower");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<CompanionFollowerController>();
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
            SceneManager.sceneLoaded += OnSceneLoaded;
            AuthenticGameDataManager.OnPlayerStateChanged += RefreshCompanionVisual;
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            AuthenticGameDataManager.OnPlayerStateChanged -= RefreshCompanionVisual;
            if (_auraMaterial != null) Destroy(_auraMaterial);
            if (_companionRoot != null) Destroy(_companionRoot);
            if (Instance == this) Instance = null;
        }

        private void Start()
        {
            _mainCam = Camera.main;
            FindPlayer();
            EnsureCompanionObject();
            RefreshCompanionVisual();
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            _mainCam = Camera.main;
            FindPlayer();
            EnsureCompanionObject();
            if (_playerTransform != null && _companionRoot != null)
                _companionRoot.transform.position = _playerTransform.position - _playerTransform.forward * 1.6f;
            RefreshCompanionVisual();
        }

        private void FindPlayer()
        {
            var ctrl = FindFirstObjectByType<PlayerMapController>();
            _playerTransform = ctrl != null ? ctrl.transform : null;
            _nextPlayerSearchTime = Time.unscaledTime + 1.0f;
        }

        private void EnsureCompanionObject()
        {
            if (_companionRoot != null) return;
            _companionRoot = new GameObject("CompanionPokemonFollower");
            DontDestroyOnLoad(_companionRoot);

            var spriteGo = new GameObject("CompanionSprite");
            spriteGo.transform.SetParent(_companionRoot.transform, false);
            spriteGo.transform.localPosition = new Vector3(0f, 0.95f, 0f);
            spriteGo.transform.localScale = Vector3.one * 0.85f;
            _spriteRenderer = spriteGo.AddComponent<SpriteRenderer>();

            var auraGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            auraGo.name = "ElementAuraRing";
            auraGo.transform.SetParent(_companionRoot.transform, false);
            auraGo.transform.localPosition = new Vector3(0f, 0.04f, 0f);
            auraGo.transform.localScale = new Vector3(0.9f, 0.02f, 0.9f);
            var col = auraGo.GetComponent<Collider>();
            if (col != null) Destroy(col);
            _auraRenderer = auraGo.GetComponent<Renderer>();
            if (_auraRenderer != null)
            {
                Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
                _auraMaterial = sh != null ? new Material(sh) : _auraRenderer.material;
                if (_auraMaterial != null)
                {
                    _auraMaterial.color = new Color(0.28f, 0.80f, 1f, 0.45f);
                    _auraRenderer.material = _auraMaterial;
                }
            }
        }

        public void RefreshCompanionVisual()
        {
            EnsureCompanionObject();
            AuthenticGameDataManager.EnsureInitialized();
            var p = AuthenticGameDataManager.Player;

            int petId = 0;
            string iconKey = "";
            if (p.activeCompanionPetId > 0)
            {
                petId = p.activeCompanionPetId;
                if (p.team != null)
                {
                    var match = p.team.Find(x => x != null && x.petId == petId);
                    if (match != null) iconKey = match.iconKey ?? "";
                }
            }
            if (petId <= 0 && p.team != null && p.team.Count > 0 && p.team[0] != null)
            {
                petId = p.team[0].petId;
                iconKey = p.team[0].iconKey ?? "";
            }
            if (petId <= 0)
            {
                petId = PlayerPrefs.GetInt("PM_StarterPetId", 20461);
            }
            if (string.IsNullOrEmpty(iconKey) && petId > 0)
            {
                var sk = AuthenticGameDataManager.GetPetSkillSet(petId);
                if (sk != null && !string.IsNullOrEmpty(sk.iconKey)) iconKey = sk.iconKey;
            }

            if (petId == _currentPetId && _spriteRenderer != null && _spriteRenderer.sprite != null)
                return;
            _currentPetId = petId;

            if (_spriteRenderer != null)
            {
                Sprite sp = !string.IsNullOrEmpty(iconKey) ? AuthenticGameDataManager.GetSprite(iconKey) : null;
                _spriteRenderer.sprite = sp;
                _spriteRenderer.enabled = sp != null;
            }
            if (_auraMaterial != null)
            {
                Color tint = petId == 20451 ? new Color(0.32f, 0.84f, 0.36f, 0.65f)
                    : petId == 20461 ? new Color(0.96f, 0.42f, 0.20f, 0.65f)
                    : petId == 20471 ? new Color(0.24f, 0.66f, 0.98f, 0.65f)
                    : new Color(0.98f, 0.84f, 0.20f, 0.65f);
                _auraMaterial.color = tint;
            }
        }

        private void Update()
        {
            // Quick gameplay hotkeys (ignored when Battle/Login overlay is open or typing in an InputField)
            bool battleOpen = BattleStageUI.Instance != null && BattleStageUI.Instance.IsBattleOpen;
            bool loginOpen = LoginStarterOverlay.Instance != null && LoginStarterOverlay.Instance.IsOpen;
            bool modalOpen = MainGameHUDController.ActiveInstance != null && MainGameHUDController.ActiveInstance.IsAnyModalOpen;
            bool dialogueOpen = StoryNpcDialogueUI.Instance != null && StoryNpcDialogueUI.Instance.IsDialogueOpen;
            bool typing = UnityEngine.EventSystems.EventSystem.current != null &&
                          UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject != null &&
                          UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject.GetComponent<UnityEngine.UI.InputField>() != null;
            if (Keyboard.current != null && !battleOpen && !loginOpen && !modalOpen && !dialogueOpen && !typing)
            {
                if (Keyboard.current.bKey.wasPressedThisFrame && BattleStageUI.Instance != null)
                {
                    BattleStageUI.Instance.StartBattle("wild", 1, "Wild Pokémon Encounter");
                }
                else if (Keyboard.current.lKey.wasPressedThisFrame && LoginStarterOverlay.Instance != null)
                {
                    LoginStarterOverlay.Instance.Show(false);
                }
            }

            if (_playerTransform == null)
            {
                if (Time.unscaledTime >= _nextPlayerSearchTime)
                    FindPlayer();
                if (_companionRoot != null && _companionRoot.activeSelf) _companionRoot.SetActive(false);
                return;
            }
            if (_companionRoot == null) EnsureCompanionObject();
            if (!_companionRoot.activeSelf) _companionRoot.SetActive(true);

            Vector3 desired = _playerTransform.position - _playerTransform.forward * 1.65f + _playerTransform.right * 0.55f;
            float dist = Vector3.Distance(_companionRoot.transform.position, desired);
            if (dist > 14f)
            {
                _companionRoot.transform.position = desired;
            }
            else
            {
                Vector3 next = Vector3.SmoothDamp(_companionRoot.transform.position, desired, ref _velocity, 0.22f);
                next.y = _playerTransform.position.y;
                _companionRoot.transform.position = next;
            }

            // Gentle bobbing + cached camera billboard for sprite
            if (_spriteRenderer != null)
            {
                _bobPhase += Time.deltaTime * (dist > 0.35f ? 9f : 3.2f);
                float bobY = Mathf.Abs(Mathf.Sin(_bobPhase)) * (dist > 0.35f ? 0.16f : 0.06f);
                _spriteRenderer.transform.localPosition = new Vector3(0f, 0.95f + bobY, 0f);
                if (_mainCam == null) _mainCam = Camera.main;
                if (_mainCam != null)
                    _spriteRenderer.transform.rotation = _mainCam.transform.rotation;
            }
        }
    }
}
