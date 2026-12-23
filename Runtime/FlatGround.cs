using Unity.Collections;
using UnityEngine;

namespace Pyre
{
    /// <summary>The simplest ground for fire: everything under a height is solid. <c>Fire.Solids = new FlatGround(0f);</c></summary>
    public sealed class FlatGround : IFireSolids
    {
        private readonly float _height;
        public FlatGround(float height) => _height = height;
        public int Version => 1;

        public void Fill(NativeArray<byte> cells, Vector3 origin, Vector3Int size, float cell)
        {
            for (var z = 0; z < size.z; z++)
            for (var y = 0; y < size.y; y++)
            {
                var solid = origin.y + (y + 0.5f) * cell < _height ? (byte)255 : (byte)0;
                var row = (z * size.y + y) * size.x;
                for (var x = 0; x < size.x; x++) cells[row + x] = solid;
            }
        }
    }
}
