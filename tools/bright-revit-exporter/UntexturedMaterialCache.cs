// Copyright 2026 BRIGHT VISION. SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;

namespace BrightVision.Export
{
    // Only for the complete untextured appearance (RGB and opacity). Do not
    // use this cache when texture/asset/document-dependent fields are present.
    // Keep the original serializer/hash on a miss, so IDs and package bytes
    // remain compatible. Keys contain values, never a Revit native handle.
    internal sealed class UntexturedMaterialCache
    {
        private struct Appearance : IEquatable<Appearance>
        {
            private readonly int rgb;
            private readonly long opacity;
            internal Appearance(byte red, byte green, byte blue, double alpha)
            { rgb = (red << 16) | (green << 8) | blue; opacity = BitConverter.DoubleToInt64Bits(alpha); }
            public bool Equals(Appearance other) { return rgb == other.rgb && opacity == other.opacity; }
            public override bool Equals(object other) { return other is Appearance && Equals((Appearance)other); }
            public override int GetHashCode() { unchecked { return (rgb * 397) ^ opacity.GetHashCode(); } }
        }
        internal const int MaximumEntries = 4096;
        private readonly Dictionary<Appearance, string> ids = new Dictionary<Appearance, string>();
        internal long Hits { get; private set; }
        internal long Misses { get; private set; }
        internal long BudgetRejections { get; private set; }
        internal int Count { get { return ids.Count; } }

        internal bool TryGet(byte red, byte green, byte blue, double opacity, out string id)
        {
            // Leave invalid-number handling to the original JSON writer.
            if (!Double.IsNaN(opacity) && !Double.IsInfinity(opacity)
                && ids.TryGetValue(new Appearance(red, green, blue, opacity), out id))
            { Hits++; return true; }
            id = null; Misses++; return false;
        }
        internal void Remember(byte red, byte green, byte blue, double opacity, string id)
        {
            if (String.IsNullOrEmpty(id) || Double.IsNaN(opacity) || Double.IsInfinity(opacity)) return;
            Appearance key = new Appearance(red, green, blue, opacity);
            if (ids.ContainsKey(key)) return;
            if (ids.Count >= MaximumEntries) { BudgetRejections++; return; }
            ids.Add(key, id);
        }
    }
}
