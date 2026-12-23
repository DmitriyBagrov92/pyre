using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Pyre.Demo
{
    /// <summary>
    /// The whole demo: put it on an empty object in an empty scene and press Play. It lays a slab of ground with a wall,
    /// a sun and a camera, and sets off one act after another. The URP renderer needs the Pyre Feature.
    /// </summary>
    public sealed class PyreDemo : MonoBehaviour, IFireSolids
    {
        public enum Act { Blast, Shaped, Fire, Jet }

        [Tooltip("Go through the acts by itself; off: stay with the one below.")] public bool Cycle = true;
        public Act Now;
        [Min(1f)] public float SecondsEach = 5f;
        [Tooltip("The sun low, for the light of the fire itself.")] public bool Dusk;

        private static readonly Bounds Slab = new Bounds(new Vector3(0f, -1f, 0f), new Vector3(60f, 2f, 60f));
        private static readonly Bounds Wall = new Bounds(new Vector3(4.5f, 1.25f, 0f), new Vector3(0.6f, 2.5f, 5f));
        private readonly Vector3 _muzzle = new Vector3(-3.5f, 1.3f, 0f);
        private Camera _camera;
        private float _age = -1f;

        /// <summary>What the fire takes as solid: this ground never changes, so one number does.</summary>
        public int Version => 1;

        public void Fill(NativeArray<byte> cells, Vector3 origin, Vector3Int size, float cell)
        {
            var i = 0;
            for (var z = 0; z < size.z; z++)
            for (var y = 0; y < size.y; y++)
            for (var x = 0; x < size.x; x++)
            {
                var p = origin + new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * cell;
                cells[i++] = Slab.Contains(p) || Wall.Contains(p) ? (byte)255 : (byte)0;
            }
        }

        private void OnEnable()
        {
            Build();
            Fire.Solids = this;
            Fire.Prepare();
        }

        private void OnDisable()
        {
            if (ReferenceEquals(Fire.Solids, this)) Fire.Solids = null;
        }

        private void Update()
        {
            var first = _age < 0f;
            _age = first ? 0f : _age + Time.deltaTime;
            if (_age > SecondsEach)
            {
                _age = 0f;
                first = true;
                if (Cycle) Now = (Act)(((int)Now + 1) % 4);
            }

            switch (Now)
            {
                case Act.Blast when first:
                    Fire.Explode(new Vector3(0f, 0.2f, 0f), Explosion.Of(2f));
                    break;
                case Act.Shaped when first:
                    var charge = Explosion.Of(1.6f);
                    charge.Axis = Vector3.up;
                    charge.Jet = 1f;
                    Fire.Explode(new Vector3(0f, 0.3f, 0f), charge);
                    break;
                case Act.Fire when _age < SecondsEach - 1.5f:
                    // A fire that creeps outwards: feed every patch that burns, every frame it does.
                    var reach = Mathf.Min(3f, 0.6f + _age * 0.8f);
                    for (var z = -3f; z <= 3f; z += 0.5f)
                    for (var x = -3f; x <= 3f; x += 0.5f)
                        if (x * x + z * z < reach * reach) Fire.Burn(new Vector3(x, 0f, z), 0.42f, 1f, 0.4f);
                    break;
                case Act.Jet when _age < SecondsEach - 1.5f:
                    var aim = Quaternion.Euler(0f, Mathf.Sin(_age * 0.9f) * 14f, 0f) * Vector3.right;
                    var stop = Wall.IntersectRay(new Ray(_muzzle, aim), out var d) ? d : 0f;
                    Fire.Jet(_muzzle, aim, 9f, stop);
                    break;
            }
        }

        private void Build()
        {
            if (_camera != null) return;
            Block(Slab, new Color(0.36f, 0.35f, 0.33f));
            Block(Wall, new Color(0.5f, 0.49f, 0.47f));
            var sun = new GameObject("Sun").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.shadows = LightShadows.Soft;
            sun.intensity = Dusk ? 0.35f : 1.6f;
            sun.color = Dusk ? new Color(0.6f, 0.7f, 1f) : new Color(1f, 0.96f, 0.9f);
            sun.transform.SetParent(transform);
            sun.transform.rotation = Quaternion.Euler(Dusk ? 14f : 42f, -35f, 0f);
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = Dusk ? new Color(0.13f, 0.15f, 0.21f) : new Color(0.42f, 0.46f, 0.52f);
            _camera = new GameObject("Camera") { tag = "MainCamera" }.AddComponent<Camera>();
            _camera.transform.SetParent(transform);
            _camera.transform.position = new Vector3(1.5f, 2.4f, -11.5f);
            _camera.transform.LookAt(new Vector3(0.6f, 2.5f, 0f));
            _camera.fieldOfView = 48f;
            _camera.allowHDR = true;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Dusk ? new Color(0.1f, 0.12f, 0.18f) : new Color(0.45f, 0.53f, 0.62f);

            // Fire is far brighter than the screen: it needs a tone curve, and a little glow does it good.
            _camera.GetUniversalAdditionalCameraData().renderPostProcessing = true;
            var look = new GameObject("Look").AddComponent<Volume>();
            look.transform.SetParent(transform);
            look.priority = 100f;
            var profile = look.profile;
            profile.Add<Tonemapping>().mode.Override(TonemappingMode.ACES);
            var bloom = profile.Add<Bloom>();
            bloom.intensity.Override(0.35f);
            bloom.threshold.Override(1.1f);
        }

        private void Block(Bounds b, Color colour)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.transform.SetParent(transform);
            go.transform.position = b.center;
            go.transform.localScale = b.size;
            var material = go.GetComponent<Renderer>().material;
            material.color = colour;
            material.SetFloat("_Smoothness", 0.05f);
        }
    }
}
