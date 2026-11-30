// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;

namespace BrightVision.Export
{
    /// <summary>
    /// 一次导出的全局“最终材质”缓存。旧缓存只在关闭贴图时使用，开启贴图后，
    /// 即便纹理文件已缓存，仍为每次回调创建 JSON、计算散列并重复调用 AddMaterial。
    /// 这里使用实际写入包内的颜色、不透明度和贴图路径作为完整值键，使两种模式共用缓存。
    /// </summary>
    internal sealed class MaterialCache
    {
        private struct Appearance : IEquatable<Appearance>
        {
            private readonly int rgb;
            private readonly long opacity;
            private readonly string map, bumpMap;
            internal Appearance(byte red, byte green, byte blue, double alpha, string map, string bumpMap)
            {
                rgb = (red << 16) | (green << 8) | blue;
                // 不四舍五入：相邻浮点数以及正负零仍与原序列化输入保持精确对应。
                opacity = BitConverter.DoubleToInt64Bits(alpha);
                this.map = map; this.bumpMap = bumpMap;
            }
            public bool Equals(Appearance other)
            {
                return rgb == other.rgb && opacity == other.opacity
                    && String.Equals(map, other.map, StringComparison.Ordinal)
                    && String.Equals(bumpMap, other.bumpMap, StringComparison.Ordinal);
            }
            public override bool Equals(object other) { return other is Appearance && Equals((Appearance)other); }
            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = rgb * 397 ^ opacity.GetHashCode();
                    hash = hash * 397 ^ (map == null ? 0 : StringComparer.Ordinal.GetHashCode(map));
                    return hash * 397 ^ (bumpMap == null ? 0 : StringComparer.Ordinal.GetHashCode(bumpMap));
                }
            }
        }

        private readonly Dictionary<Appearance, string> ids = new Dictionary<Appearance, string>();
        internal long Hits { get; private set; }
        internal long Misses { get; private set; }
        internal int Count { get { return ids.Count; } }

        internal bool TryGet(byte red, byte green, byte blue, double opacity, string map, string bumpMap, out string id)
        {
            // 非有限数仍交回原 JSON 写入器验证，不能通过缓存跳过原有错误处理。
            if (!Double.IsNaN(opacity) && !Double.IsInfinity(opacity)
                && ids.TryGetValue(new Appearance(red, green, blue, opacity, map, bumpMap), out id))
            { Hits++; return true; }
            id = null; Misses++; return false;
        }

        internal void Remember(byte red, byte green, byte blue, double opacity, string map, string bumpMap, string id)
        {
            if (String.IsNullOrEmpty(id) || Double.IsNaN(opacity) || Double.IsInfinity(opacity)) return;
            Appearance key = new Appearance(red, green, blue, opacity, map, bumpMap);
            if (ids.ContainsKey(key)) return;
            // 每个唯一输出材质仅保留一个小型值键，生命周期随 ExportContext 结束。
            // 不沿用旧缓存的 4096 条上限，避免越过上限后同一材质再次反复序列化。
            // 只应在 writer.AddMaterial 成功后调用，不能缓存未真正写入的材质 ID。
            ids.Add(key, id);
        }
    }
}
