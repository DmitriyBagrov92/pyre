using System.Threading.Tasks;
using UnityEngine;

namespace Pyre
{
    /// <summary>Three smooth noises (−1..1) and their curl, in two small textures that tile every 16 units. The same on every machine.</summary>
    internal static class FireNoise
    {
        private const int Side = 64, Period = 16;

        private static float Value(int x, int y, int z, int seed)
        {
            unchecked
            {
                var h = (uint)((x & (Period - 1)) * 374761393 + (y & (Period - 1)) * 668265263 + (z & (Period - 1)) * 1440662683 + seed * 1274126177);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 65535) / 32767.5f - 1f;
            }
        }

        private static float Ease(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

        public static void Make(out Texture3D noise, out Texture3D swirl)
        {
            var v = new Vector3[Side * Side * Side];
            Parallel.For(0, Side, z =>
            {
                for (var y = 0; y < Side; y++)
                for (var x = 0; x < Side; x++)
                {
                    int i = x / 4, j = y / 4, k = z / 4;
                    float a = Ease(x / 4f - i), b = Ease(y / 4f - j), c = Ease(z / 4f - k);
                    var sum = Vector3.zero;
                    for (var q = 0; q < 8; q++)
                    {
                        int ox = q & 1, oy = (q >> 1) & 1, oz = q >> 2;
                        var w = (ox == 1 ? a : 1f - a) * (oy == 1 ? b : 1f - b) * (oz == 1 ? c : 1f - c);
                        sum += w * new Vector3(Value(i + ox, j + oy, k + oz, 11), Value(i + ox, j + oy, k + oz, 12), Value(i + ox, j + oy, k + oz, 13));
                    }

                    v[(z * Side + y) * Side + x] = sum;
                }
            });

            var curl = new Color[v.Length];
            var plain = new Color[v.Length];
            Parallel.For(0, Side, z =>
            {
                Vector3 At(int x, int y, int l) => v[((l & (Side - 1)) * Side + (y & (Side - 1))) * Side + (x & (Side - 1))];
                for (var y = 0; y < Side; y++)
                for (var x = 0; x < Side; x++)
                {
                    var i = (z * Side + y) * Side + x;
                    Vector3 dx = (At(x + 1, y, z) - At(x - 1, y, z)) * 2f, dy = (At(x, y + 1, z) - At(x, y - 1, z)) * 2f, dz = (At(x, y, z + 1) - At(x, y, z - 1)) * 2f;
                    plain[i] = new Color(v[i].x, v[i].y, v[i].z);
                    curl[i] = new Color(dy.z - dz.y, dz.x - dx.z, dx.y - dy.x);
                }
            });
            noise = Texture(plain, "Pyre noise");
            swirl = Texture(curl, "Pyre swirl");
        }

        private static Texture3D Texture(Color[] texels, string name)
        {
            var t = new Texture3D(Side, Side, Side, TextureFormat.RGBAHalf, false)
            {
                name = name, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave,
            };
            t.SetPixels(texels);
            t.Apply(false, true);
            return t;
        }
    }
}
