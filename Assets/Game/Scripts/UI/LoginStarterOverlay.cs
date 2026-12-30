using System;
using PokeMaster.Data;
using PokeMaster.Network;
using PokeMaster.Player;
using UnityEngine;
using UnityEngine.UI;

namespace PokeMaster.UI
{
    /// <summary>
    /// Login / Register / Guest + Starter Character (6 protagonists) & Starter Pokemon selector.
    /// Shows automatically if no starter has been chosen yet, and can be re-opened anytime via
    /// LoginStarterOverlay.Instance.Show().
    /// </summary>
    public class LoginStarterOverlay : MonoBehaviour
    {
        public static LoginStarterOverlay Instance { get; private set; }

        private Canvas _canvas;
        private GameObject _root;
        private Font _font;

        private GameObject _authPanel;
        private GameObject _starterPanel;

        private InputField _inpAccount;
        private InputField _inpPassword;
        private InputField _inpTrainerName;
        private Text _txtAuthStatus;

        private string _selectedCharKey = "HT_ZJ_ZhuJueNan";
        private string _selectedCharName = "Red";
        private int _selectedPetId = 20461;
        private Text _txtStarterSummary;
        private bool _authBusy;
        private bool _isFreshAccount;

        private static readonly (string key, string name)[] StarterChars =
        {
            ("HT_ZJ_ZhuJueNan", "Red"),
            ("HT_ZJ_ZhuJueNv", "Leaf"),
            ("HT_ZJ_ShaoNian", "Brendan"),
            ("HT_ZJ_ShaoNv", "May"),
            ("HT_ZJ_ZhengTai", "Lucas"),
            ("HT_ZJ_LuoLi", "Dawn"),
        };

        private static readonly (int petId, string name, string elem)[] StarterPets =
        {
            (20451, "Bulbasaur", "Grass"),
            (20461, "Charmander", "Fire"),
            (20471, "Squirtle", "Water"),
            (20412, "Pikachu", "Electric"),
        };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            Instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            if (Instance != null) return;
            var go = new GameObject("PokeMaster_LoginStarterOverlay");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<LoginStarterOverlay>();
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
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            BuildUI();

            bool starterDone = PlayerPrefs.GetInt("PM_StarterSelected", 0) == 1;
            _root.SetActive(!starterDone);
            if (!starterDone) ShowAuthStep();
        }

        public bool IsOpen => _root != null && _root.activeSelf;

        public void Show(bool jumpToStarter = false)
        {
            if (_root == null) return;
            _root.SetActive(true);
            if (jumpToStarter) ShowStarterStep();
            else ShowAuthStep();
        }

        public void Hide()
        {
            if (_root != null) _root.SetActive(false);
        }

        private void ShowAuthStep()
        {
            _authPanel.SetActive(true);
            _starterPanel.SetActive(false);
            _txtAuthStatus.text = "Sign in, register, or play as Guest.";
        }

        private void ShowStarterStep()
        {
            _authPanel.SetActive(false);
            _starterPanel.SetActive(true);
            RefreshStarterSummary();
        }

        private void OnLoginClicked()
        {
            if (_authBusy) return;
            string acct = _inpAccount.text.Trim();
            string pwd = _inpPassword.text;
            if (string.IsNullOrEmpty(acct) || string.IsNullOrEmpty(pwd))
            {
                _txtAuthStatus.text = "Please enter account ID and password.";
                return;
            }
            _txtAuthStatus.text = "Logging in...";
            if (GameServerClient.Instance == null)
            {
                _txtAuthStatus.text = "Server client unavailable — use Guest mode.";
                return;
            }
            _authBusy = true;
            GameServerClient.Instance.Login(acct, pwd, (ok, msg) =>
            {
                _authBusy = false;
                _txtAuthStatus.text = msg;
                if (ok)
                {
                    _isFreshAccount = false;
                    if (PlayerPrefs.GetInt("PM_StarterSelected", 0) == 1) Hide();
                    else ShowStarterStep();
                }
            });
        }

        private void OnRegisterClicked()
        {
            if (_authBusy) return;
            string acct = _inpAccount.text.Trim();
            string pwd = _inpPassword.text;
            string tName = string.IsNullOrWhiteSpace(_inpTrainerName.text) ? acct : _inpTrainerName.text.Trim();
            if (acct.Length < 3 || pwd.Length < 6)
            {
                _txtAuthStatus.text = "Account >= 3 chars, password >= 6 chars.";
                return;
            }
            _txtAuthStatus.text = "Registering...";
            if (GameServerClient.Instance == null)
            {
                _txtAuthStatus.text = "Server client unavailable — use Guest mode.";
                return;
            }
            _authBusy = true;
            GameServerClient.Instance.Register(acct, pwd, tName, (ok, msg) =>
            {
                _authBusy = false;
                _txtAuthStatus.text = msg;
                if (ok)
                {
                    _isFreshAccount = true;
                    ShowStarterStep();
                }
            });
        }

        private void OnGuestClicked()
        {
            if (_authBusy) return;
            PlayerPrefs.DeleteKey("PM_Server_AuthToken");
            PlayerPrefs.Save();
            _isFreshAccount = false;
            string tName = _inpTrainerName.text.Trim();
            if (!string.IsNullOrEmpty(tName))
                AuthenticGameDataManager.Player.trainerName = tName;
            ShowStarterStep();
        }

        private void OnConfirmStarterClicked()
        {
            if (_authBusy) return;
            AuthenticGameDataManager.EnsureInitialized();
            var p = AuthenticGameDataManager.Player;

            string petName = "Charmander";
            for (int i = 0; i < StarterPets.Length; i++)
                if (StarterPets[i].petId == _selectedPetId) petName = StarterPets[i].name;

            var sk = AuthenticGameDataManager.GetPetSkillSet(_selectedPetId);
            string petRarity = (sk != null && !string.IsNullOrEmpty(sk.rarity)) ? sk.rarity : "A";
            string petIcon = (sk != null && !string.IsNullOrEmpty(sk.iconKey)) ? sk.iconKey : "";

            Action applyLocalStarter = () =>
            {
                PlayerPrefs.SetInt("PM_StarterSelected", 1);
                PlayerPrefs.SetString("PM_SelectedCharKey", _selectedCharKey);
                PlayerPrefs.SetString("PM_SelectedCharName", _selectedCharName);
                PlayerPrefs.SetInt("PM_StarterPetId", _selectedPetId);
                PlayerPrefs.Save();

                if (!p.ownedPetIds.Contains(_selectedPetId))
                    p.ownedPetIds.Add(_selectedPetId);
                p.activeCompanionPetId = _selectedPetId;

                if (_isFreshAccount || p.team.Count == 0)
                {
                    p.team.Clear();
                    p.team.Add(new OwnedMonsterSlot
                    {
                        petId = _selectedPetId,
                        name = petName,
                        rarity = petRarity,
                        iconKey = petIcon,
                        level = Mathf.Max(5, p.level),
                        stars = 3,
                        baseHp = 75,
                        baseAtk = 82,
                        baseDef = 68,
                        baseSpatk = 90,
                        baseSpdef = 68,
                        baseSpd = 85,
                    });
                }
                else
                {
                    int existingIdx = p.team.FindIndex(m => m != null && m.petId == _selectedPetId);
                    if (existingIdx > 0)
                    {
                        var picked = p.team[existingIdx];
                        p.team.RemoveAt(existingIdx);
                        p.team.Insert(0, picked);
                    }
                    else if (existingIdx < 0)
                    {
                        p.team.Insert(0, new OwnedMonsterSlot
                        {
                            petId = _selectedPetId,
                            name = petName,
                            rarity = petRarity,
                            iconKey = petIcon,
                            level = Mathf.Max(5, p.level),
                            stars = 3,
                            baseHp = 75,
                            baseAtk = 82,
                            baseDef = 68,
                            baseSpatk = 90,
                            baseSpdef = 68,
                            baseSpd = 85,
                        });
                    }
                }

                AuthenticGameDataManager.NotifyPlayerStateChanged();
                CompanionFollowerController.Instance?.RefreshCompanionVisual();
                _isFreshAccount = false;
                Hide();
            };

            if (p.isServerConnected && GameServerClient.Instance != null)
            {
                _authBusy = true;
                _txtStarterSummary.text = "Confirming starter with server...";
                GameServerClient.Instance.SelectStarter(_selectedCharKey, _selectedPetId, (ok, msg) =>
                {
                    _authBusy = false;
                    if (ok) applyLocalStarter();
                    else _txtStarterSummary.text = $"Starter selection failed: {msg}";
                });
                return;
            }

            applyLocalStarter();
        }

        private void RefreshStarterSummary()
        {
            string petName = "Charmander";
            for (int i = 0; i < StarterPets.Length; i++)
                if (StarterPets[i].petId == _selectedPetId) petName = StarterPets[i].name;
            _txtStarterSummary.text = $"Trainer: {_selectedCharName}   •   Partner: {petName}";
        }

        private void BuildUI()
        {
            _canvas = gameObject.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 140;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            gameObject.AddComponent<GraphicRaycaster>();

            _root = CreateRect("LoginStarterRoot", transform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero).gameObject;
            _root.AddComponent<Image>().color = new Color(0.03f, 0.06f, 0.12f, 0.94f);

            // AUTH PANEL
            _authPanel = CreateRect("AuthPanel", _root.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-340f, -260f), new Vector2(340f, 260f)).gameObject;
            _authPanel.AddComponent<Image>().color = new Color(0.07f, 0.13f, 0.24f, 0.98f);
            var title = CreateText(_authPanel.transform, "POKÉMASTER", 38, FontStyle.Bold, TextAnchor.MiddleCenter, new Color(1f, 0.88f, 0.30f));
            SetRect(title.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(20f, -72f), new Vector2(-20f, -14f));

            _inpAccount = CreateInput(_authPanel.transform, "Account ID (min 3 chars)", -96f, false);
            _inpPassword = CreateInput(_authPanel.transform, "Password (min 6 chars)", -162f, true);
            _inpTrainerName = CreateInput(_authPanel.transform, "Trainer Name (optional)", -228f, false);

            _txtAuthStatus = CreateText(_authPanel.transform, "", 17, FontStyle.Italic, TextAnchor.MiddleCenter, new Color(0.75f, 0.90f, 1f));
            SetRect(_txtAuthStatus.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(20f, -304f), new Vector2(-20f, -270f));

            var btnRow = CreateRect("AuthBtns", _authPanel.transform, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(24f, 92f), new Vector2(-24f, 148f));
            var hlg = btnRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.spacing = 12f;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = true;
            CreateButton(btnRow, "LOGIN", new Color(0.18f, 0.58f, 0.92f), 20, OnLoginClicked);
            CreateButton(btnRow, "REGISTER", new Color(0.22f, 0.68f, 0.42f), 20, OnRegisterClicked);

            var guestBtn = CreateButton(_authPanel.transform, "PLAY AS GUEST (LOCAL)", new Color(0.32f, 0.38f, 0.50f), 18, OnGuestClicked);
            SetRect(guestBtn.GetComponent<RectTransform>(), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(24f, 24f), new Vector2(-24f, 76f));

            // STARTER PANEL
            _starterPanel = CreateRect("StarterPanel", _root.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-460f, -300f), new Vector2(460f, 300f)).gameObject;
            _starterPanel.AddComponent<Image>().color = new Color(0.07f, 0.13f, 0.24f, 0.98f);
            var stTitle = CreateText(_starterPanel.transform, "CHOOSE TRAINER & PARTNER", 32, FontStyle.Bold, TextAnchor.MiddleCenter, new Color(1f, 0.88f, 0.30f));
            SetRect(stTitle.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(20f, -66f), new Vector2(-20f, -12f));

            var charLbl = CreateText(_starterPanel.transform, "1. Select Trainer (6 Protagonists):", 20, FontStyle.Bold, TextAnchor.MiddleLeft, Color.white);
            SetRect(charLbl.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(36f, -110f), new Vector2(-36f, -74f));

            var charRow = CreateRect("CharRow", _starterPanel.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(36f, -196f), new Vector2(-36f, -116f));
            var chHlg = charRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            chHlg.spacing = 10f;
            chHlg.childForceExpandWidth = true;
            chHlg.childForceExpandHeight = true;
            for (int i = 0; i < StarterChars.Length; i++)
            {
                var c = StarterChars[i];
                CreateButton(charRow, c.name, new Color(0.16f, 0.34f, 0.58f), 19, () =>
                {
                    _selectedCharKey = c.key;
                    _selectedCharName = c.name;
                    RefreshStarterSummary();
                });
            }

            var petLbl = CreateText(_starterPanel.transform, "2. Select Starter Pokémon:", 20, FontStyle.Bold, TextAnchor.MiddleLeft, Color.white);
            SetRect(petLbl.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(36f, -252f), new Vector2(-36f, -214f));

            var petRow = CreateRect("PetRow", _starterPanel.transform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(36f, -366f), new Vector2(-36f, -258f));
            var pHlg = petRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            pHlg.spacing = 14f;
            pHlg.childForceExpandWidth = true;
            pHlg.childForceExpandHeight = true;
            for (int i = 0; i < StarterPets.Length; i++)
            {
                var pet = StarterPets[i];
                Color col = pet.elem == "Fire" ? new Color(0.84f, 0.34f, 0.18f)
                    : pet.elem == "Water" ? new Color(0.18f, 0.52f, 0.86f)
                    : pet.elem == "Grass" ? new Color(0.24f, 0.66f, 0.30f)
                    : new Color(0.82f, 0.68f, 0.14f);
                CreateButton(petRow, $"{pet.name}\n({pet.elem})", col, 20, () =>
                {
                    _selectedPetId = pet.petId;
                    RefreshStarterSummary();
                });
            }

            _txtStarterSummary = CreateText(_starterPanel.transform, "", 24, FontStyle.Bold, TextAnchor.MiddleCenter, new Color(0.55f, 0.92f, 1f));
            SetRect(_txtStarterSummary.rectTransform, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(36f, 108f), new Vector2(-36f, 160f));

            var startBtn = CreateButton(_starterPanel.transform, "START ADVENTURE", new Color(0.20f, 0.72f, 0.42f), 24, OnConfirmStarterClicked);
            SetRect(startBtn.GetComponent<RectTransform>(), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-200f, 26f), new Vector2(200f, 92f));
        }

        private InputField CreateInput(Transform parent, string placeholder, float topY, bool isPassword)
        {
            var go = new GameObject("Input");
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            SetRect(rt, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(28f, topY - 48f), new Vector2(-28f, topY));
            go.AddComponent<Image>().color = new Color(0.03f, 0.06f, 0.12f, 0.98f);
            var inp = go.AddComponent<InputField>();
            inp.contentType = isPassword ? InputField.ContentType.Password : InputField.ContentType.Standard;

            var ph = CreateText(go.transform, placeholder, 18, FontStyle.Italic, TextAnchor.MiddleLeft, new Color(0.55f, 0.65f, 0.78f));
            SetRect(ph.rectTransform, Vector2.zero, Vector2.one, new Vector2(14f, 0f), new Vector2(-14f, 0f));
            var txt = CreateText(go.transform, "", 20, FontStyle.Normal, TextAnchor.MiddleLeft, Color.white);
            SetRect(txt.rectTransform, Vector2.zero, Vector2.one, new Vector2(14f, 0f), new Vector2(-14f, 0f));
            inp.placeholder = ph;
            inp.textComponent = txt;
            return inp;
        }

        private Button CreateButton(Transform parent, string label, Color color, int size, Action onClick)
        {
            var go = new GameObject("Btn");
            go.transform.SetParent(parent, false);
            go.AddComponent<RectTransform>();
            go.AddComponent<Image>().color = color;
            var btn = go.AddComponent<Button>();
            btn.onClick.AddListener(() => onClick?.Invoke());
            var txt = CreateText(go.transform, label, size, FontStyle.Bold, TextAnchor.MiddleCenter, Color.white);
            SetRect(txt.rectTransform, Vector2.zero, Vector2.one, new Vector2(6f, 4f), new Vector2(-6f, -4f));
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

        private static void SetRect(RectTransform rt, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
        {
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = oMin;
            rt.offsetMax = oMax;
        }
    }
}
