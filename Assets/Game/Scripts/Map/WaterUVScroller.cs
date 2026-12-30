using UnityEngine;

namespace PokeMaster.Map
{
    /// <summary>
    /// Scrolls _BaseMap UVs on URP water materials for dual-layer UE3 water motion:
    /// Submesh 0 (HT_ZhuCheng_Water01_Mat sky-blue base) scrolls at (0.025, -0.045),
    /// Submesh 1 (HT_ZhuCheng_Water02_Mat foam/caustic overlay 5cm above) cross-scrolls at (-0.04, 0.025).
    /// </summary>
    [RequireComponent(typeof(Renderer))]
    public class WaterUVScroller : MonoBehaviour
    {
        [SerializeField] private Vector2 baseLayerSpeed = new Vector2(0.025f, -0.045f);
        [SerializeField] private Vector2 causticLayerSpeed = new Vector2(-0.04f, 0.025f);

        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private Renderer _renderer;
        private Material[] _cachedMaterials;
        private bool[] _isTopLayerFlags;
        private bool[] _hasBaseMapFlags;
        private Vector2 _offsetBase;
        private Vector2 _offsetCaustic;

        private void Awake()
        {
            _renderer = GetComponent<Renderer>();
            if (_renderer != null)
            {
                _cachedMaterials = _renderer.materials;
                _isTopLayerFlags = new bool[_cachedMaterials.Length];
                _hasBaseMapFlags = new bool[_cachedMaterials.Length];
                for (int i = 0; i < _cachedMaterials.Length; i++)
                {
                    var mat = _cachedMaterials[i];
                    _isTopLayerFlags[i] = mat != null && (i > 0 || mat.name.IndexOf("Water02", System.StringComparison.OrdinalIgnoreCase) >= 0);
                    _hasBaseMapFlags[i] = mat != null && mat.HasProperty(BaseMapId);
                }
            }
        }

        private void OnDestroy()
        {
            if (_cachedMaterials != null)
            {
                for (int i = 0; i < _cachedMaterials.Length; i++)
                {
                    if (_cachedMaterials[i] != null) Destroy(_cachedMaterials[i]);
                }
                _cachedMaterials = null;
            }
        }

        private void Update()
        {
            if (_cachedMaterials == null || _cachedMaterials.Length == 0)
                return;

            _offsetBase += baseLayerSpeed * Time.deltaTime;
            _offsetBase.x %= 1f;
            _offsetBase.y %= 1f;

            _offsetCaustic += causticLayerSpeed * Time.deltaTime;
            _offsetCaustic.x %= 1f;
            _offsetCaustic.y %= 1f;

            for (int i = 0; i < _cachedMaterials.Length; i++)
            {
                var mat = _cachedMaterials[i];
                if (mat == null || _hasBaseMapFlags == null || !_hasBaseMapFlags[i])
                    continue;
                mat.SetTextureOffset(BaseMapId, _isTopLayerFlags[i] ? _offsetCaustic : _offsetBase);
            }
        }
    }
}
