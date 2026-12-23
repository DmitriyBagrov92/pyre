using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Pyre
{
    /// <summary>
    /// Draws the fires. Add it to the URP renderer. The rays are marched at a part of the resolution, only where a fire's
    /// box covers the screen, and laid over the finished picture; with no fire it adds no pass at all.
    /// </summary>
    public sealed class PyreFeature : ScriptableRendererFeature
    {
        [Range(1, 6), Tooltip("1 = full resolution, 2 = half each way (a quarter of the pixels).")] public int Downscale = 2;

        private FirePass _pass;

        public override void Create() => _pass = new FirePass { renderPassEvent = RenderPassEvent.AfterRenderingTransparents };

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var volume = FireVolume.Instance;
            if (volume == null || volume.Material == null || !FireVolume.Draw) return;
            ref var camera = ref renderingData.cameraData;
            if (camera.renderType != CameraRenderType.Base || camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView) return;
            var front = volume.Front(out _pass.Front, out _pass.Age, out _pass.Strength);
            if (!front && !volume.Visible) return;
            _pass.Volume = volume;
            _pass.HasFront = front;
            _pass.Downscale = Mathf.Max(1, Downscale);
            _pass.ConfigureInput(ScriptableRenderPassInput.Depth | (front ? ScriptableRenderPassInput.Color : ScriptableRenderPassInput.None));
            renderer.EnqueuePass(_pass);
        }

        /// <summary>The part of the screen (0..1) a box covers. False: none of it.</summary>
        internal static bool Covers(Camera camera, Vector3 origin, float size, out Rect part)
        {
            part = new Rect(0f, 0f, 1f, 1f);
            Vector2 min = Vector2.one * 2f, max = Vector2.one * -2f;
            int behind = 0;
            for (var i = 0; i < 8; i++)
            {
                var p = camera.WorldToViewportPoint(origin + new Vector3(i & 1, (i >> 1) & 1, i >> 2) * size);
                if (p.z < camera.nearClipPlane)
                {
                    behind++;
                    continue;
                }

                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }

            if (behind == 8) return false;
            if (behind > 0) return true; // the eye is in it or beside it
            min = Vector2.Max(min, Vector2.zero);
            max = Vector2.Min(max, Vector2.one);
            if (max.x <= min.x || max.y <= min.y) return false;
            part = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            return true;
        }

        private sealed class FirePass : ScriptableRenderPass
        {
            public FireVolume Volume;
            public int Downscale;
            public bool HasFront;
            public Vector4 Front;
            public float Age, Strength;

            private static readonly int LowId = Shader.PropertyToID("_PyreLow"), FrontId = Shader.PropertyToID("_Front"), AgeId = Shader.PropertyToID("_FrontAge"), StrengthId = Shader.PropertyToID("_FrontStrength");
            private readonly List<FireBox> _seen = new List<FireBox>();
            private readonly List<Rect> _parts = new List<Rect>();
            private readonly List<MaterialPropertyBlock> _blocks = new List<MaterialPropertyBlock>();
            private Vector3 _eye;
            private readonly System.Comparison<FireBox> _farFirst;

            private sealed class Data
            {
                public FirePass Pass;
                public Material Material;
                public int Width, Height;
                public bool Front, Fire;
            }

            public FirePass()
            {
                profilingSampler = new ProfilingSampler("Pyre fire");
                _farFirst = (a, b) => (b.Centre - _eye).sqrMagnitude.CompareTo((a.Centre - _eye).sqrMagnitude);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                if (Volume == null || Volume.Material == null) return;
                var resources = frame.Get<UniversalResourceData>();
                var camera = frame.Get<UniversalCameraData>();
                if (!resources.cameraDepthTexture.IsValid()) return;

                _seen.Clear();
                _parts.Clear();
                _eye = camera.camera.transform.position;
                foreach (var b in Volume.Boxes)
                    if (b.Active && Covers(camera.camera, b.Origin, b.Size, out _)) _seen.Add(b);
                _seen.Sort(_farFirst);
                for (var i = 0; i < _seen.Count; i++)
                {
                    Covers(camera.camera, _seen[i].Origin, _seen[i].Size, out var part);
                    _parts.Add(part);
                    if (_blocks.Count <= i) _blocks.Add(new MaterialPropertyBlock());
                    Volume.Dress(_seen[i], _blocks[i]);
                }

                var front = HasFront && resources.cameraOpaqueTexture.IsValid();
                if (_seen.Count == 0 && !front) return;
                Volume.Dress();
                var material = Volume.Material;
                material.SetVector(FrontId, Front);
                material.SetFloat(AgeId, Age);
                material.SetFloat(StrengthId, Strength);

                var full = camera.cameraTargetDescriptor;
                var low = TextureHandle.nullHandle;
                if (_seen.Count > 0)
                {
                    int width = Mathf.Max(1, full.width / Downscale), height = Mathf.Max(1, full.height / Downscale);
                    low = graph.CreateTexture(new TextureDesc(width, height)
                    {
                        colorFormat = GraphicsFormat.R16G16B16A16_SFloat, clearBuffer = true, clearColor = Color.clear, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "_PyreLow",
                    });
                    using var builder = graph.AddRasterRenderPass<Data>("Pyre march", out var data, profilingSampler);
                    data.Pass = this;
                    data.Material = material;
                    data.Width = width;
                    data.Height = height;
                    builder.UseTexture(resources.cameraDepthTexture);
                    builder.SetRenderAttachment(low, 0);
                    builder.SetGlobalTextureAfterPass(low, LowId);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (Data d, RasterGraphContext c) =>
                    {
                        for (var i = 0; i < d.Pass._seen.Count; i++)
                        {
                            var r = d.Pass._parts[i];
                            c.cmd.EnableScissorRect(new Rect(r.x * d.Width, r.y * d.Height, r.width * d.Width, r.height * d.Height));
                            c.cmd.DrawProcedural(Matrix4x4.identity, d.Material, 0, MeshTopology.Triangles, 3, 1, d.Pass._blocks[i]);
                        }

                        c.cmd.DisableScissorRect();
                    });
                }

                using (var builder = graph.AddRasterRenderPass<Data>("Pyre lay", out var data, profilingSampler))
                {
                    data.Material = material;
                    data.Front = front;
                    data.Fire = _seen.Count > 0;
                    if (data.Fire) builder.UseTexture(low);
                    builder.UseTexture(resources.cameraDepthTexture);
                    if (front) builder.UseTexture(resources.cameraOpaqueTexture);
                    builder.SetRenderAttachment(resources.activeColorTexture, 0);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc(static (Data d, RasterGraphContext c) =>
                    {
                        if (d.Front) c.cmd.DrawProcedural(Matrix4x4.identity, d.Material, 2, MeshTopology.Triangles, 3);
                        if (d.Fire) c.cmd.DrawProcedural(Matrix4x4.identity, d.Material, 1, MeshTopology.Triangles, 3);
                    });
                }
            }
        }
    }
}
