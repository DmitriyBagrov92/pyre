using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace Pyre
{
    /// <summary>One box of air with a fire in it: its grids, what feeds it, and how long it still has to run.</summary>
    internal sealed class FireBox
    {
        /// <summary>A blast's first burst, fed to the gas for a few steps.</summary>
        internal struct Source
        {
            public Vector4 At, Axis, How;
            public int Steps;
        }

        public const int MostSources = 8; // (as in PyreFire.compute)
        public const float BlastSeconds = 9f, FlameSeconds = 3f, BurnsAsBlast = 6f;

        public RenderTexture Flow, Pressure, Fine, Light;
        public Texture3D Solid;
        public NativeArray<byte> Cells;
        public Texture2D Bed;
        public readonly Fragments Fragments;
        public readonly List<Source> Sources = new List<Source>();

        public Vector3 Origin;
        public float Size;
        public bool Active;
        public float Left;            // seconds it still runs unless fed
        public float Behind;          // time not simulated yet
        public float Clock;           // seconds simulated since it was lit
        public float SinceBlast;      // … since the last blast in it
        public float SinceFed;
        public float Force, Seed;
        public Color DustColour;

        public bool SolidKnown;
        public int SolidVersion;
        public float SolidAge;

        public bool HasJet, HasBed;
        public Vector4 JetFrom, JetWay;
        public readonly List<int> Patches = new List<int>();

        private float _nextAsk;
        private bool _asked;
        private int _life;
        private readonly Action<AsyncGPUReadbackRequest> _answer;

        public FireBox(int fragments)
        {
            Fragments = new Fragments(fragments);
            _answer = Answer;
        }

        public Vector3 Centre => Origin + Vector3.one * (Size * 0.5f);
        /// <summary>Does it burn as a blast (fast, swelling) or as open flame?</summary>
        public bool Blasting => SinceBlast < BurnsAsBlast;

        /// <summary>Is the point inside, at least <paramref name="margin"/> of its size from every side?</summary>
        public bool Holds(Vector3 p, float margin)
        {
            var r = (p - Origin) / Size;
            return r.x > margin && r.x < 1f - margin && r.z > margin && r.z < 1f - margin && r.y > Mathf.Min(margin, 0.04f) && r.y < 1f - margin;
        }

        public void Kindle(Vector3 centre, float size)
        {
            Size = size;
            Origin = centre - Vector3.one * (size * 0.5f);
            Active = true;
            Behind = Clock = SinceFed = 0f;
            SinceBlast = 1000f;
            Force = 1f;
            SolidKnown = false;
            Sources.Clear();
            Fragments.Clear();
            _nextAsk = 0f;
            _life++;
        }

        public void PutOut()
        {
            Active = false;
            Left = 0f;
            _life++;
        }

        /// <summary>Once nothing feeds it, asks the GPU now and then whether anything is left; when not, it goes to sleep early.</summary>
        public void AskIfEmpty()
        {
            if (_asked || SinceFed < 1.2f || Clock < _nextAsk || !SystemInfo.supportsAsyncGPUReadback) return;
            _nextAsk = Clock + 0.4f;
            _asked = true;
            _askedLife = _life;
            AsyncGPUReadback.Request(Fine, 3, TextureFormat.RGBAHalf, _answer);
        }

        private int _askedLife;

        private void Answer(AsyncGPUReadbackRequest request)
        {
            _asked = false;
            if (request.hasError || !Active || _askedLife != _life || SinceFed < 1.2f) return;
            for (var z = 0; z < request.layerCount; z++)
            {
                var texels = request.GetData<ushort>(z);
                for (var i = 0; i < texels.Length; i += 4)
                    if (Mathf.HalfToFloat(texels[i]) > 0.03f || Mathf.HalfToFloat(texels[i + 1]) > 0.03f || Mathf.HalfToFloat(texels[i + 2]) > 0.002f) return;
            }

            PutOut();
        }
    }
}
