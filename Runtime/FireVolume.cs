using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Pyre
{
    /// <summary>
    /// Runs every fire in the scene: gives each a box of air, feeds and steps the burning gas in it (PyreFire.compute),
    /// shares out the lamps, hands the smoke on. With nothing burning it does nothing. Use it through <see cref="Fire"/>.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    [DisallowMultipleComponent]
    public sealed class FireVolume : MonoBehaviour
    {
        /// <summary>One step of the gas, s. Always the same: the fire does not depend on the frame rate.</summary>
        public const float Step = 1f / 60f;
        /// <summary>The most steps in one frame: below 15 frames a second fire goes slower rather than slowing the game further.</summary>
        public const int MostSteps = 4;
        private const int BedSide = 64;
        private const float FrontSeconds = 0.6f;

        public static FireVolume Instance { get; private set; }
        /// <summary>Switches for measuring what each half costs.</summary>
        public static bool Simulate = true, Draw = true;

        private struct Patch
        {
            public Vector3 At;
            public float Radius, Intensity, Smoke;
        }

        private struct Blast
        {
            public Vector3 At;
            public Explosion What;
            public float Age;
        }

        private readonly List<FireBox> _boxes = new List<FireBox>();
        private readonly List<Patch> _patches = new List<Patch>();
        private readonly List<int> _homeless = new List<int>();
        private readonly List<Blast> _blasts = new List<Blast>();
        private bool _jetOn;
        private Vector3 _jetFrom, _jetWay;
        private float _jetLength;
        private FireBox _jetBox;

        private FireBudget _budget;
        private ComputeShader _gas;
        private Material _material;
        private RenderTexture _flowB, _pressureB, _fineB, _curl, _divergence, _hat, _trail;
        private Texture3D _noise, _swirl;
        private GraphicsBuffer[] _trailBuffers;
        private int _nextTrailBuffer;
        private Color[] _bed;
        private Light[] _lamps;
        private FireRandom _random;

        /// <summary>Fires burning or settling now.</summary>
        public int ActiveBoxes
        {
            get
            {
                var n = 0;
                foreach (var b in _boxes)
                    if (b.Active) n++;
                return n;
            }
        }

        public int LightsOn { get; private set; }
        /// <summary>A jet was fed in the last frame (its flames burn on for a moment after it is let go).</summary>
        public bool JetLit { get; private set; }
        /// <summary>Steps of the gas computed so far (stands still when nothing burns).</summary>
        public long StepsDone { get; private set; }
        /// <summary>Fragments in the air.</summary>
        public int FragmentsInTheAir
        {
            get
            {
                var n = 0;
                foreach (var b in _boxes)
                    if (b.Active) n += b.Fragments.Count;
                return n;
            }
        }

        public Material Material => _material;
        public bool Visible => Draw && ActiveBoxes > 0;
        internal IReadOnlyList<FireBox> Boxes => _boxes;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Forget()
        {
            Instance = null;
            Simulate = Draw = true;
        }

        /// <summary>The scene's fire, made on first use.</summary>
        public static FireVolume Ensure()
        {
            if (Instance != null) return Instance._gas != null ? Instance : null;
            if (!Application.isPlaying) return null;
            var volume = new GameObject("[Pyre] Fire").AddComponent<FireVolume>();
            return volume._gas != null ? volume : null;
        }

        private void Awake() => Initialise();
        private void OnDestroy() => Shutdown();
        private void LateUpdate() => Tick(Time.deltaTime);

        /// <summary>Sets it up (Awake does it; a test in edit mode calls it itself).</summary>
        public void Initialise()
        {
            if (_gas != null) return;
            if (Instance != null && Instance != this)
            {
                if (Application.isPlaying) Destroy(this);
                return;
            }

            Instance = this;
            var gas = Resources.Load<ComputeShader>("PyreFire");
            var shader = Resources.Load<Shader>("PyreFire");
            if (gas == null || shader == null || !SystemInfo.supportsComputeShaders)
            {
                Debug.LogWarning("[Pyre] No compute shaders (or the package's Resources are missing): no fire.");
                enabled = false;
                return;
            }

            _gas = gas;
            _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _random = new FireRandom((uint)System.Environment.TickCount | 1u);
            FireNoise.Make(out _noise, out _swirl);
            K.Find(gas);
            _bed = new Color[BedSide * BedSide];
            Allocate();
        }

        public void Shutdown()
        {
            if (Instance == this) Instance = null;
            if (_gas == null) return;
            Release();
            _gas = null;
            Kill(_noise);
            Kill(_swirl);
            Kill(_material);
        }

        /// <summary>Makes the grids anew for a changed <see cref="Fire.Budget"/>.</summary>
        internal void Rebuild()
        {
            if (_gas == null) return;
            Release();
            Allocate();
        }

        private void Allocate()
        {
            _budget = Fire.Budget;
            int n = _budget.Cells, m = n * 2;
            _flowB = Grid(n, RenderTextureFormat.ARGBHalf, "Pyre flow");
            _pressureB = Grid(n, RenderTextureFormat.RGHalf, "Pyre pressure");
            _curl = Grid(n, RenderTextureFormat.ARGBHalf, "Pyre curl");
            _divergence = Grid(n, RenderTextureFormat.RHalf, "Pyre divergence");
            _fineB = Grid(m, RenderTextureFormat.ARGBHalf, "Pyre gas", true);
            _hat = Grid(m, RenderTextureFormat.ARGBHalf, "Pyre gas carried");
            _trail = Grid(m, RenderTextureFormat.RGHalf, "Pyre trails");
            _trailBuffers = new GraphicsBuffer[MostSteps * _budget.Boxes]; // one a step: none is written while an earlier step waits to read it
            for (var i = 0; i < _trailBuffers.Length; i++) _trailBuffers[i] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _budget.Fragments, Fragments.Trail.Stride);
            _lamps = new Light[_budget.Lights];
            for (var i = 0; i < _lamps.Length; i++)
            {
                var go = new GameObject("Fire light " + i) { hideFlags = HideFlags.DontSave };
                go.transform.SetParent(transform, false);
                _lamps[i] = go.AddComponent<Light>();
                _lamps[i].type = LightType.Point;
                _lamps[i].shadows = LightShadows.None;
                _lamps[i].enabled = false;
            }

            _boxes.Add(NewBox());
            // Every program runs once on the empty box: they are built now, not in the middle of the first blast.
            var box = _boxes[0];
            box.Kindle(transform.position, 8f);
            Clear(box);
            Move(box, box.Origin, box.Size);
            StepBox(box, true);
            LightBox(box);
            box.PutOut();
        }

        private void Release()
        {
            foreach (var rt in new[] { _flowB, _pressureB, _curl, _divergence, _fineB, _hat, _trail }) Free(rt);
            foreach (var b in _trailBuffers) b.Release();
            foreach (var l in _lamps)
                if (l != null) Kill(l.gameObject);
            AsyncGPUReadback.WaitAllRequests(); // (a box may still be asked whether it is empty)
            foreach (var b in _boxes)
            {
                Free(b.Flow);
                Free(b.Pressure);
                Free(b.Fine);
                Free(b.Light);
                Kill(b.Solid);
                Kill(b.Bed);
                b.Cells.Dispose();
            }

            _boxes.Clear();
            _patches.Clear();
            _blasts.Clear();
            _jetOn = false;
            _jetBox = null;
            LightsOn = 0;
        }

        private static void Free(RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Kill(rt);
        }

        private static void Kill(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o);
            else DestroyImmediate(o);
        }

        private static RenderTexture Grid(int side, RenderTextureFormat format, string name, bool mips = false)
        {
            var rt = new RenderTexture(side, side, 0, format, RenderTextureReadWrite.Linear)
            {
                name = name, dimension = TextureDimension.Tex3D, volumeDepth = side, enableRandomWrite = true, useMipMap = mips, autoGenerateMips = false,
                filterMode = mips ? FilterMode.Trilinear : FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
            };
            rt.Create();
            return rt;
        }

        private FireBox NewBox()
        {
            var n = _budget.Cells;
            return new FireBox(_budget.Fragments)
            {
                Flow = Grid(n, RenderTextureFormat.ARGBHalf, "Pyre flow"), Pressure = Grid(n, RenderTextureFormat.RGHalf, "Pyre pressure"),
                Fine = Grid(n * 2, RenderTextureFormat.ARGBHalf, "Pyre gas", true), Light = Grid(n, RenderTextureFormat.ARGBHalf, "Pyre light"),
                Solid = new Texture3D(n, n, n, TextureFormat.R8, false) { name = "Pyre solids", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave },
                Cells = new NativeArray<byte>(n * n * n, Allocator.Persistent),
                Bed = new Texture2D(BedSide, BedSide, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None) { name = "Pyre bed", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave },
            };
        }

        // ---------------------------------------------------------------- what burns

        /// <summary>Puts everything out.</summary>
        public void Clear()
        {
            foreach (var b in _boxes) b.PutOut();
            _blasts.Clear();
            _patches.Clear();
            _jetOn = false;
            _jetBox = null;
            Lamps();
        }

        public void Explode(Vector3 at, Explosion e)
        {
            e.Axis = e.Axis.sqrMagnitude > 1e-4f ? e.Axis.normalized : Vector3.up;
            var random = new FireRandom(e.Seed != 0 ? e.Seed : _random.NextSeed());
            _blasts.Add(new Blast { At = at, What = e });
            if (e.Radius <= 0f) return; // light and smoke only

            var size = e.BoxSize;
            var box = Joins(at, size);
            if (box == null)
            {
                box = Take(true);
                box.Kindle(e.BoxCentre(at), size);
                Clear(box);
            }

            box.Left = FireBox.BlastSeconds;
            box.SinceBlast = box.SinceFed = 0f;
            box.Force = e.Force;
            box.Seed = random.Next() * 7f;
            box.DustColour = e.DustColour;
            if (box.Sources.Count >= FireBox.MostSources) box.Sources.RemoveAt(0);
            box.Sources.Add(new FireBox.Source
            {
                At = V(at + Vector3.up * (e.Radius * 0.45f), e.Radius * 0.7f), Axis = V(e.Axis, e.Jet), How = new Vector4(box.Seed, e.Fuel, e.Dust, 0f), Steps = 3,
            });
            box.Fragments.Throw(at, e.Radius, e.Fragments, e.Axis, e.Jet, ref random);
        }

        public void Burn(Vector3 at, float radius, float intensity, float smoke)
        {
            if (radius > 0f && intensity > 0f) _patches.Add(new Patch { At = at, Radius = radius, Intensity = intensity, Smoke = smoke });
        }

        public void Jet(Vector3 from, Vector3 way, float length)
        {
            if (length <= 0.05f || way.sqrMagnitude < 1e-6f) return;
            _jetOn = true;
            _jetFrom = from;
            _jetWay = way.normalized;
            _jetLength = length;
        }

        /// <summary>The fire this blast goes off in, if one near enough and of a like size burns there already.</summary>
        private FireBox Joins(Vector3 at, float size)
        {
            foreach (var b in _boxes)
                if (b.Active && b.Left > 1f && b.Size > size * 0.6f && b.Size < size * 2.5f && b.Holds(at, 0.25f)) return b;
            if (Free() != null) return null;
            foreach (var b in _boxes)
                if (b.Active && b.Holds(at, 0.12f)) return b;
            return null;
        }

        private FireBox Free()
        {
            foreach (var b in _boxes)
                if (!b.Active) return b;
            if (_boxes.Count >= _budget.Boxes) return null;
            var box = NewBox();
            _boxes.Add(box);
            return box;
        }

        /// <summary>A box to burn in. None free: a blast takes the one nearest its end, a flame only one whose blast is long over.</summary>
        private FireBox Take(bool blast)
        {
            var box = Free();
            if (box != null) return box;
            foreach (var b in _boxes)
            {
                if (!blast && (b.SinceFed < 3f || b.HasBed || b.HasJet)) continue;
                if (box == null || b.Left < box.Left) box = b;
            }

            if (box == _jetBox) _jetBox = null;
            return box;
        }

        private static Vector4 V(Vector3 v, float w) => new Vector4(v.x, v.y, v.z, w);

        // ---------------------------------------------------------------- a frame

        /// <summary>One frame (LateUpdate does it; a test calls it itself).</summary>
        public void Tick(float dt)
        {
            if (_gas == null) return;
            if (dt > 0f) // (a paused game holds its fires still)
            {
                PlaceJet();
                PlacePatches();
                foreach (var b in _boxes)
                    if (b.Active) RunBox(b, dt);
                Smoke();
            }

            Lamps();
            if (dt <= 0f) return;
            for (var i = _blasts.Count - 1; i >= 0; i--)
            {
                var b = _blasts[i];
                b.Age += dt;
                _blasts[i] = b;
                if (b.Age > Mathf.Max(FrontSeconds, b.What.LightSeconds, b.What.SmokeSeconds)) _blasts.RemoveAt(i);
            }

            _patches.Clear();
            _jetOn = false;
        }

        private void PlaceJet()
        {
            JetLit = _jetOn;
            foreach (var b in _boxes) b.HasJet = false;
            if (!_jetOn) return;
            var tip = _jetFrom + _jetWay * _jetLength;
            var box = _jetBox != null && _jetBox.Active ? _jetBox : null;
            var size = Mathf.Clamp(Mathf.Max(4.5f, _jetLength * 1.45f), 2.6f, 18f);
            var centre = _jetFrom + _jetWay * (_jetLength * 0.5f) + Vector3.up * (0.4f + 0.14f * size);
            if (box == null)
            {
                foreach (var b in _boxes)
                    if (b.Active && b.Size < size * 2.2f && b.Holds(_jetFrom, 0.1f) && b.Holds(tip, 0.1f)) box = b;
                if (box == null)
                {
                    box = Take(false);
                    if (box == null) return; // everything burns already
                    box.Kindle(centre, size);
                    Clear(box);
                }

                _jetBox = box;
            }
            else if (!box.Holds(_jetFrom, 0.07f) || !box.Holds(tip, 0.07f))
            {
                // It is aimed out of its box: the box goes along, the flames in it stay where they were.
                var to = Mathf.Max(size, Mathf.Min(box.Size, size * 1.6f));
                Move(box, centre - Vector3.one * (to * 0.5f), to);
            }

            box.HasJet = true;
            box.JetFrom = V(_jetFrom, 1f);
            box.JetWay = V(_jetWay, _jetLength);
            box.Left = Mathf.Max(box.Left, FireBox.FlameSeconds);
            box.SinceFed = 0f;
        }

        private void PlacePatches()
        {
            foreach (var b in _boxes)
            {
                b.Patches.Clear();
                b.HasBed = false;
            }

            if (_patches.Count == 0) return;
            _homeless.Clear();
            for (var i = 0; i < _patches.Count; i++)
                if (!House(i)) _homeless.Add(i);

            if (_homeless.Count > 0)
            {
                var bounds = new Bounds(_patches[_homeless[0]].At, Vector3.zero);
                foreach (var i in _homeless) bounds.Encapsulate(_patches[i].At);
                // Next to a fire that still has room to grow: its box grows. Else a box of its own.
                FireBox grows = null;
                foreach (var b in _boxes)
                {
                    if (!b.Active || b.Patches.Count == 0 || b.HasJet || b.Blasting) continue;
                    var both = bounds;
                    foreach (var i in b.Patches) both.Encapsulate(_patches[i].At);
                    if (BedSize(both) > 14f) continue;
                    grows = b;
                    bounds = both;
                    break;
                }

                if (grows != null)
                {
                    var size = Mathf.Max(BedSize(bounds) * 1.12f, grows.Size); // (a little more than it needs: it does not grow every frame)
                    Move(grows, BedCentre(bounds, size) - Vector3.one * (size * 0.5f), size);
                }
                else
                {
                    var box = Take(false);
                    if (box != null)
                    {
                        var size = Mathf.Min(BedSize(bounds), 18f);
                        box.Kindle(BedCentre(bounds, size), size);
                        Clear(box);
                        box.Left = FireBox.FlameSeconds;
                    }
                }

                foreach (var i in _homeless) House(i);
            }

            foreach (var b in _boxes)
                if (b.Active && b.Patches.Count > 0) PaintBed(b);
        }

        private bool House(int i)
        {
            foreach (var b in _boxes)
            {
                if (!b.Active || !b.Holds(_patches[i].At, 0.07f)) continue;
                b.Patches.Add(i);
                return true;
            }

            return false;
        }

        private static float BedSize(Bounds b) => Mathf.Max(5f, Mathf.Max(b.size.x, b.size.z) + 4f, b.size.y + 4f);
        private static Vector3 BedCentre(Bounds b, float size) => new Vector3(b.center.x, b.min.y + 0.36f * size, b.center.z);

        /// <summary>The burning ground of a box as a small map: how high it lies and how hard it burns.</summary>
        private void PaintBed(FireBox box)
        {
            System.Array.Clear(_bed, 0, _bed.Length);
            var h = box.Size / BedSide;
            foreach (var i in box.Patches)
            {
                var p = _patches[i];
                var r = Mathf.Max(p.Radius, h);
                int x0 = Mathf.Max(0, Mathf.FloorToInt((p.At.x - r - box.Origin.x) / h)), x1 = Mathf.Min(BedSide - 1, Mathf.CeilToInt((p.At.x + r - box.Origin.x) / h));
                int z0 = Mathf.Max(0, Mathf.FloorToInt((p.At.z - r - box.Origin.z) / h)), z1 = Mathf.Min(BedSide - 1, Mathf.CeilToInt((p.At.z + r - box.Origin.z) / h));
                for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++)
                {
                    float dx = box.Origin.x + (x + 0.5f) * h - p.At.x, dz = box.Origin.z + (z + 0.5f) * h - p.At.z;
                    var w = Mathf.Max(0f, 1f - (dx * dx + dz * dz) / (r * r)) * p.Intensity;
                    ref var t = ref _bed[z * BedSide + x];
                    t.g += w;
                    t.r += w * (p.At.y - box.Origin.y);
                }
            }

            for (var i = 0; i < _bed.Length; i++)
            {
                if (_bed[i].g <= 1f) continue;
                _bed[i].r /= _bed[i].g;
                _bed[i].g = 1f;
            }

            box.Bed.SetPixels(_bed);
            box.Bed.Apply(false);
            box.HasBed = true;
            box.Left = Mathf.Max(box.Left, FireBox.FlameSeconds);
            box.SinceFed = 0f;
        }

        private void RunBox(FireBox box, float dt)
        {
            box.Left -= dt;
            if (box.Left <= 0f)
            {
                box.PutOut();
                return;
            }

            if (!Simulate) return;
            Ground(box, dt);
            box.Behind = Mathf.Min(box.Behind + dt, MostSteps * Step + 1e-4f);
            var stepped = false;
            while (box.Behind >= Step - 1e-5f)
            {
                box.Behind -= Step;
                StepBox(box, false);
                stepped = true;
            }

            if (!stepped) return;
            LightBox(box);
            box.AskIfEmpty();
        }

        private void Ground(FireBox box, float dt)
        {
            box.SolidAge += dt;
            var solids = Fire.Solids;
            var version = solids?.Version ?? 0;
            if (box.SolidKnown && (version == box.SolidVersion || box.SolidAge < 0.1f)) return; // (ground that slides changes every frame: ten times a second will do)
            box.SolidKnown = true;
            box.SolidVersion = version;
            box.SolidAge = 0f;
            if (solids != null) solids.Fill(box.Cells, box.Origin, Vector3Int.one * _budget.Cells, box.Size / _budget.Cells);
            else
                for (var i = 0; i < box.Cells.Length; i++) box.Cells[i] = 0;
            box.Solid.SetPixelData(box.Cells, 0);
            box.Solid.Apply(false);
        }

        private void Smoke()
        {
            var smoke = Fire.Smoke;
            if (smoke == null) return;
            foreach (var b in _blasts)
            {
                if (!b.What.Smokes(b.Age)) continue;
                var climb = b.Age / b.What.SmokeSeconds;
                smoke.Emit(b.At + Vector3.up * (b.What.Radius * (0.3f + 0.6f * climb)), Mathf.Max(0.4f, b.What.Radius * 0.5f) * Mathf.Lerp(0.35f, 1f, b.Age / 0.5f),
                    Vector3.up * b.What.SmokeRise + b.What.Axis * (b.What.Jet * b.What.Radius * 1.7f), b.What.SmokeRate, 0.9f, b.What.SmokeColour);
            }

            // Burning ground: a few of the patches a frame stand for all of them.
            var n = _patches.Count;
            for (var k = Mathf.Min(3, n); k > 0; k--)
            {
                var p = _patches[Mathf.Min(n - 1, (int)(_random.Next() * n))];
                if (p.Smoke > 0f) smoke.Emit(p.At + Vector3.up * 0.7f, p.Radius * 1.3f, Vector3.up * 1.6f, p.Smoke * Mathf.Min(n, 40) / 40f, 1.6f, new Color(0.13f, 0.12f, 0.11f));
            }
        }

        // ---------------------------------------------------------------- lamps

        private void Lamps()
        {
            var used = 0;
            for (var i = _blasts.Count - 1; i >= 0 && used < _lamps.Length; i--) // the newest first
            {
                var b = _blasts[i];
                var strength = b.What.LightAt(b.Age);
                if (strength <= 0f) continue;
                Lamp(ref used, b.At + Vector3.up * (0.3f + b.What.Radius * 0.3f), strength * (0.85f + 0.3f * Mathf.PerlinNoise(b.Age * 30f, b.At.x)), b.What.LightRange, b.What.LightColour);
            }

            var clock = 0f;
            foreach (var b in _boxes)
                if (b.Active) clock = Mathf.Max(clock, b.Clock);
            if (_jetOn && used < _lamps.Length) Lamp(ref used, _jetFrom + _jetWay * (_jetLength * 0.85f), 2.5f * Flicker(clock, 0f), 9f, new Color(1f, 0.55f, 0.2f));
            var n = _patches.Count;
            var most = Mathf.Min(Mathf.Min(_lamps.Length - used, 4), n);
            for (var k = 0; k < most; k++)
            {
                var at = _patches[(int)((k + 0.5f) / most * n)].At; // spread through the list: a fire is one glow, not a point
                Lamp(ref used, at + Vector3.up * 0.8f, 3f * Flicker(clock, at.x), 9f, new Color(1f, 0.55f, 0.2f));
            }

            for (var i = used; i < _lamps.Length; i++)
                if (_lamps[i].enabled) _lamps[i].enabled = false;
            LightsOn = used;
        }

        private static float Flicker(float t, float seed) => 0.8f + 0.2f * Mathf.PerlinNoise(t * 9f, seed);

        private void Lamp(ref int used, Vector3 at, float intensity, float range, Color colour)
        {
            var l = _lamps[used++];
            l.enabled = true;
            l.transform.position = at;
            l.intensity = intensity;
            l.range = range;
            l.color = colour;
        }

        // ---------------------------------------------------------------- the gas

        private static readonly Vector4[] SourceAt = new Vector4[FireBox.MostSources], SourceAxis = new Vector4[FireBox.MostSources], SourceHow = new Vector4[FireBox.MostSources];

        private void Go(int kernel, int side)
        {
            var g = (side + 3) / 4;
            _gas.Dispatch(kernel, g, g, g);
        }

        private void Where(FireBox box)
        {
            var g = _gas;
            g.SetInt(K.N, _budget.Cells);
            g.SetInt(K.M, _budget.Cells * 2);
            g.SetVector(K.Origin, box.Origin);
            g.SetFloat(K.Size, box.Size);
            g.SetFloat(K.Cell, box.Size / _budget.Cells);
            g.SetVector(K.Wind, Fire.Wind);
        }

        private void Clear(FireBox box)
        {
            Where(box);
            _gas.SetTexture(K.Clear, K.FlowOut, box.Flow);
            _gas.SetTexture(K.Clear, K.PressureOut, box.Pressure);
            _gas.SetTexture(K.Clear, K.FineOut, box.Fine);
            Go(K.Clear, _budget.Cells * 2);
            box.Fine.GenerateMips();
        }

        /// <summary>Puts the box elsewhere (whole cells away, if it keeps its size: nothing is blurred); what burns in it stays where it is in the world.</summary>
        private void Move(FireBox box, Vector3 origin, float size)
        {
            Vector3 old = box.Origin;
            var oldSize = box.Size;
            if (Mathf.Approximately(size, oldSize))
            {
                var cell = size / _budget.Cells;
                var by = (origin - old) / cell;
                origin = old + new Vector3(Mathf.Round(by.x), Mathf.Round(by.y), Mathf.Round(by.z)) * cell;
            }

            box.Origin = origin;
            box.Size = size;
            box.SolidKnown = false;
            Where(box);
            _gas.SetVector(K.OldOrigin, old);
            _gas.SetFloat(K.OldSize, oldSize);
            _gas.SetTexture(K.MoveFlow, K.FlowIn, box.Flow);
            _gas.SetTexture(K.MoveFlow, K.FlowOut, _flowB);
            _gas.SetTexture(K.MoveFlow, K.PressureOut, _pressureB);
            Go(K.MoveFlow, _budget.Cells);
            _gas.SetTexture(K.MoveFine, K.FineIn, box.Fine);
            _gas.SetTexture(K.MoveFine, K.FineOut, _fineB);
            Go(K.MoveFine, _budget.Cells * 2);
            (box.Flow, _flowB) = (_flowB, box.Flow);
            (box.Pressure, _pressureB) = (_pressureB, box.Pressure);
            (box.Fine, _fineB) = (_fineB, box.Fine);
            box.Fine.GenerateMips();
        }

        private void StepBox(FireBox box, bool everything)
        {
            var g = _gas;
            int n = _budget.Cells, m = n * 2;
            Where(box);
            g.SetFloat(K.Dt, Step);
            g.SetFloat(K.Clock, box.Clock);
            g.SetFloat(K.Seed, box.Seed);
            var blast = box.Blasting;
            g.SetFloat(K.Expand, blast ? 2.9f * Mathf.Lerp(0.75f, 1f, box.Force) : 0.9f);
            g.SetFloat(K.Buoyancy, blast ? 7.5f : 8.5f);
            g.SetFloat(K.Vorticity, blast ? 9f : 4f);
            g.SetFloat(K.Turbulence, blast ? 24f : 6f);
            g.SetFloat(K.Rate, blast ? 20f : 8f);
            g.SetFloat(K.Cool, blast ? 1.5f : 0.75f);
            g.SetFloat(K.Radiate, blast ? 1.4f : 0.8f);
            g.SetFloat(K.SootMake, blast ? 0.55f : 0.10f);
            g.SetFloat(K.SootFade, blast ? box.SinceBlast > 0.7f ? 1.5f : 0.8f : 0.7f);
            g.SetVector(K.JetFrom, box.HasJet ? box.JetFrom : Vector4.zero);
            g.SetVector(K.JetWay, box.JetWay);
            g.SetFloat(K.BedOn, box.HasBed ? 1f : 0f);

            for (var i = 0; i < box.Sources.Count; i++)
            {
                var s = box.Sources[i];
                SourceAt[i] = s.At;
                SourceAxis[i] = s.Axis;
                SourceHow[i] = s.How;
                s.Steps--;
                box.Sources[i] = s;
            }

            g.SetInt(K.SourceCount, box.Sources.Count);
            g.SetVectorArray(K.SourceAt, SourceAt);
            g.SetVectorArray(K.SourceAxis, SourceAxis);
            g.SetVectorArray(K.SourceHow, SourceHow);
            for (var i = box.Sources.Count - 1; i >= 0; i--)
                if (box.Sources[i].Steps <= 0) box.Sources.RemoveAt(i);

            // ---- the flow
            g.SetTexture(K.AdvectFlow, K.FlowIn, box.Flow);
            g.SetTexture(K.AdvectFlow, K.FlowOut, _flowB);
            g.SetTexture(K.AdvectFlow, K.Solid, box.Solid);
            Go(K.AdvectFlow, n);
            (box.Flow, _flowB) = (_flowB, box.Flow);

            g.SetTexture(K.Curl, K.FlowIn, box.Flow);
            g.SetTexture(K.Curl, K.CurlOut, _curl);
            g.SetTexture(K.Curl, K.Solid, box.Solid);
            Go(K.Curl, n);

            g.SetTexture(K.Forces, K.FlowIn, box.Flow);
            g.SetTexture(K.Forces, K.FlowOut, _flowB);
            g.SetTexture(K.Forces, K.CurlIn, _curl);
            g.SetTexture(K.Forces, K.FineIn, box.Fine);
            g.SetTexture(K.Forces, K.Solid, box.Solid);
            g.SetTexture(K.Forces, K.Noise, _noise);
            g.SetTexture(K.Forces, K.Swirl, _swirl);
            Go(K.Forces, n);
            (box.Flow, _flowB) = (_flowB, box.Flow);

            g.SetTexture(K.Divergence, K.FlowIn, box.Flow);
            g.SetTexture(K.Divergence, K.FineIn, box.Fine);
            g.SetTexture(K.Divergence, K.DivOut, _divergence);
            g.SetTexture(K.Divergence, K.Solid, box.Solid);
            g.SetTexture(K.Divergence, K.Noise, _noise);
            Go(K.Divergence, n);

            g.SetTexture(K.Walls, K.PressureIn, box.Pressure);
            g.SetTexture(K.Walls, K.PressureOut, _pressureB);
            g.SetTexture(K.Walls, K.Solid, box.Solid);
            Go(K.Walls, n);
            (box.Pressure, _pressureB) = (_pressureB, box.Pressure);

            g.SetTexture(K.Jacobi, K.DivIn, _divergence);
            for (var i = 0; i < _budget.Pressure; i++)
            {
                g.SetTexture(K.Jacobi, K.PressureIn, box.Pressure);
                g.SetTexture(K.Jacobi, K.PressureOut, _pressureB);
                Go(K.Jacobi, n);
                (box.Pressure, _pressureB) = (_pressureB, box.Pressure);
            }

            g.SetTexture(K.Project, K.FlowIn, box.Flow);
            g.SetTexture(K.Project, K.PressureIn, box.Pressure);
            g.SetTexture(K.Project, K.FlowOut, _flowB);
            Go(K.Project, n);
            (box.Flow, _flowB) = (_flowB, box.Flow);

            // ---- what the fragments leave behind them
            var trails = box.Fragments.Step(Step);
            g.SetFloat(K.TrailsOn, trails > 0 ? 1f : 0f);
            if (trails > 0 || everything)
            {
                g.SetTexture(K.ClearTrails, K.TrailOut, _trail);
                Go(K.ClearTrails, m);
                var buffer = _trailBuffers[_nextTrailBuffer++ % _trailBuffers.Length];
                buffer.SetData(box.Fragments.Trails, 0, 0, Mathf.Max(trails, 1));
                g.SetBuffer(K.Trails, K.TrailList, buffer);
                g.SetTexture(K.Trails, K.TrailOut, _trail);
                g.SetTexture(K.Trails, K.Noise, _noise);
                g.Dispatch(K.Trails, Mathf.Max(trails, 1), 1, 1);
            }

            // ---- what burns
            g.SetTexture(K.AdvectFine, K.FlowIn, box.Flow);
            g.SetTexture(K.AdvectFine, K.FineIn, box.Fine);
            g.SetTexture(K.AdvectFine, K.FineOut, _hat);
            Go(K.AdvectFine, m);

            g.SetTexture(K.Burn, K.FlowIn, box.Flow);
            g.SetTexture(K.Burn, K.FineIn, box.Fine);
            g.SetTexture(K.Burn, K.FineHat, _hat);
            g.SetTexture(K.Burn, K.FineOut, _fineB);
            g.SetTexture(K.Burn, K.Solid, box.Solid);
            g.SetTexture(K.Burn, K.TrailIn, _trail);
            g.SetTexture(K.Burn, K.Bed, box.Bed);
            g.SetTexture(K.Burn, K.Noise, _noise);
            Go(K.Burn, m);
            (box.Fine, _fineB) = (_fineB, box.Fine);
            box.Fine.GenerateMips(); // the next step asks them where there is gas

            box.Clock += Step;
            box.SinceBlast += Step;
            box.SinceFed += Step;
            if (!everything) StepsDone++;
        }

        private void LightBox(FireBox box)
        {
            Where(box);
            _gas.SetVector(K.Sun, SunWay);
            _gas.SetTexture(K.Light, K.FineIn, box.Fine);
            _gas.SetTexture(K.Light, K.LightOut, box.Light);
            Go(K.Light, _budget.Cells);
        }

        // ---------------------------------------------------------------- drawing (PyreFeature asks)

        private static Vector3 SunWay => RenderSettings.sun != null ? -RenderSettings.sun.transform.forward : Vector3.up;
        private static readonly Vector3[] UpDown = { Vector3.up, Vector3.down };
        private readonly Color[] _sky = new Color[2];

        internal int Steps => _budget.Steps;

        /// <summary>The light of the scene, for the earth in the air.</summary>
        internal void Dress()
        {
            var sun = RenderSettings.sun;
            var colour = sun != null && sun.isActiveAndEnabled ? sun.color.linear * sun.intensity : Color.black;
            RenderSettings.ambientProbe.Evaluate(UpDown, _sky);
            _material.SetVector(K.PyreSunDir, SunWay);
            _material.SetVector(K.PyreSun, colour);
            _material.SetVector(K.PyreSky, _sky[0]);
            _material.SetVector(K.PyreGround, _sky[1]);
        }

        internal void Dress(FireBox box, MaterialPropertyBlock to)
        {
            // Earth in a blast is the ground's; soot over open flame is dark. After a blast in burning oil the one becomes the other.
            var soot = Mathf.InverseLerp(FireBox.BurnsAsBlast, FireBox.BlastSeconds, box.SinceBlast);
            to.SetTexture(K.Fine, box.Fine);
            to.SetTexture(K.LightMap, box.Light);
            to.SetVector(K.Box, V(box.Origin, box.Size));
            to.SetVector(K.DustColour, Vector4.Lerp(box.DustColour, new Vector4(0.10f, 0.092f, 0.085f), soot));
            to.SetVector(K.DustGlow, Vector4.Lerp(new Vector4(0.62f, 0.5f, 0.4f), new Vector4(0.17f, 0.15f, 0.13f), soot));
            to.SetFloat(K.FireGain, Mathf.Lerp(0.8f, 0.85f, soot));
            to.SetFloat(K.StepCount, _budget.Steps);
        }

        /// <summary>The newest blast whose front is still on its way.</summary>
        internal bool Front(out Vector4 at, out float age, out float strength)
        {
            for (var i = _blasts.Count - 1; i >= 0; i--)
            {
                var b = _blasts[i];
                if (b.What.Front <= 0f || b.What.Radius <= 0f || b.Age >= FrontSeconds) continue;
                at = V(b.At + Vector3.up * (b.What.Radius * 0.45f), b.What.Radius);
                age = b.Age;
                strength = b.What.Front;
                return true;
            }

            at = default;
            age = strength = 0f;
            return false;
        }

        // ---------------------------------------------------------------- measuring

        internal FireMeasure Measure()
        {
            var r = new FireMeasure();
            double fx = 0, fy = 0, fz = 0, dx = 0, dy = 0, dz = 0;
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            foreach (var box in _boxes)
            {
                if (!box.Active) continue;
                var side = _budget.Cells * 2;
                var request = AsyncGPUReadback.Request(box.Fine, 0, TextureFormat.RGBAHalf);
                request.WaitForCompletion();
                if (request.hasError) continue;
                var cell = box.Size / side;
                var volume = cell * cell * cell;
                for (var z = 0; z < side; z++)
                {
                    var layer = request.GetData<ushort>(z);
                    for (var y = 0; y < side; y++)
                    for (var x = 0; x < side; x++)
                    {
                        var i = (y * side + x) * 4;
                        if ((layer[i] | layer[i + 1] | layer[i + 2]) == 0) continue;
                        float heat = Mathf.HalfToFloat(layer[i]), fuel = Mathf.HalfToFloat(layer[i + 1]), dust = Mathf.HalfToFloat(layer[i + 2]);
                        var sum = heat + fuel + dust;
                        if (float.IsNaN(sum) || float.IsInfinity(sum))
                        {
                            r.Broken++;
                            continue;
                        }

                        var at = box.Origin + new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * cell;
                        r.Hottest = Mathf.Max(r.Hottest, heat);
                        r.Fuel += fuel * volume;
                        var d = dust * volume;
                        r.Dust += d;
                        dx += d * at.x;
                        dy += d * at.y;
                        dz += d * at.z;
                        if (heat < 0.42f) continue; // (under it the shader draws no flame)
                        r.Flame += volume;
                        fx += volume * at.x;
                        fy += volume * at.y;
                        fz += volume * at.z;
                        min = Vector3.Min(min, at);
                        max = Vector3.Max(max, at);
                    }
                }
            }

            if (r.Dust > 0f) r.DustCentre = new Vector3((float)(dx / r.Dust), (float)(dy / r.Dust), (float)(dz / r.Dust));
            if (r.Flame <= 0f) return r;
            r.Centre = new Vector3((float)(fx / r.Flame), (float)(fy / r.Flame), (float)(fz / r.Flame));
            r.Min = min;
            r.Max = max;
            return r;
        }

        /// <summary>Kernels and property names.</summary>
        private static class K
        {
            public static int Clear, MoveFlow, MoveFine, AdvectFlow, Curl, Forces, Divergence, Walls, Jacobi, Project, AdvectFine, Burn, ClearTrails, Trails, Light;

            public static void Find(ComputeShader g)
            {
                Clear = g.FindKernel("Clear"); MoveFlow = g.FindKernel("MoveFlow"); MoveFine = g.FindKernel("MoveFine"); AdvectFlow = g.FindKernel("AdvectFlow");
                Curl = g.FindKernel("Curl"); Forces = g.FindKernel("Forces"); Divergence = g.FindKernel("Divergence"); Walls = g.FindKernel("Walls");
                Jacobi = g.FindKernel("Jacobi"); Project = g.FindKernel("Project"); AdvectFine = g.FindKernel("AdvectFine"); Burn = g.FindKernel("Burn");
                ClearTrails = g.FindKernel("ClearTrails"); Trails = g.FindKernel("Trails"); Light = g.FindKernel("Light");
            }

            private static int P(string name) => Shader.PropertyToID(name);
            public static readonly int N = P("_N"), M = P("_M"), Origin = P("_Origin"), OldOrigin = P("_OldOrigin"), Size = P("_Size"), OldSize = P("_OldSize"), Cell = P("_Cell"),
                Dt = P("_Dt"), Clock = P("_Clock"), Seed = P("_Seed"), Wind = P("_Wind"), Sun = P("_Sun");
            public static readonly int FlowIn = P("_FlowIn"), FlowOut = P("_FlowOut"), FineIn = P("_FineIn"), FineHat = P("_FineHat"), FineOut = P("_FineOut"),
                CurlIn = P("_CurlIn"), CurlOut = P("_CurlOut"), PressureIn = P("_PressureIn"), PressureOut = P("_PressureOut"), DivIn = P("_DivIn"), DivOut = P("_DivOut"),
                Solid = P("_Solid"), TrailIn = P("_TrailIn"), TrailOut = P("_TrailOut"), TrailList = P("_TrailList"), Bed = P("_Bed"), LightOut = P("_LightOut"), Noise = P("_Noise"), Swirl = P("_Swirl");
            public static readonly int SourceAt = P("_SourceAt"), SourceAxis = P("_SourceAxis"), SourceHow = P("_SourceHow"), SourceCount = P("_SourceCount"),
                JetFrom = P("_JetFrom"), JetWay = P("_JetWay"), BedOn = P("_BedOn"), TrailsOn = P("_TrailsOn");
            public static readonly int Expand = P("_Expand"), Buoyancy = P("_Buoyancy"), Vorticity = P("_Vorticity"), Turbulence = P("_Turbulence"), Rate = P("_Rate"),
                Cool = P("_Cool"), Radiate = P("_Radiate"), SootMake = P("_SootMake"), SootFade = P("_SootFade");
            public static readonly int PyreSunDir = P("_PyreSunDir"), PyreSun = P("_PyreSun"), PyreSky = P("_PyreSky"), PyreGround = P("_PyreGround");
            public static readonly int Fine = P("_Fine"), LightMap = P("_Light"), Box = P("_Box"), DustColour = P("_DustColour"), DustGlow = P("_DustGlow"), FireGain = P("_FireGain"), StepCount = P("_Steps");
        }
    }
}
