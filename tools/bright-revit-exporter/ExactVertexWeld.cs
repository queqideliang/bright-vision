using System;
using System.Collections.Generic;
using System.IO;

namespace BrightVision.Export
{
    // One invocation is one already bounded component/material/
    // transform batch. No state or dictionary survives between invocations.
    internal static class ExactVertexWeld
    {
        internal sealed class Mesh
        {
            internal double[] Positions, Normals, Uv;
            internal int[] Indices;
            internal int UniqueVertices;
        }

        // Full IEEE-754 bit equality: +0 and -0 intentionally remain distinct.
        // NaN/Infinity are rejected before construction, never normalized.
        private struct Key : IEquatable<Key>
        {
            private readonly long a,b,c,d,e,f,g,h;
            internal Key(double[] p,double[] n,double[] uv,int i)
            { a=Bits(p[i*3]);b=Bits(p[i*3+1]);c=Bits(p[i*3+2]);d=Bits(n[i*3]);e=Bits(n[i*3+1]);f=Bits(n[i*3+2]);g=Bits(uv[i*2]);h=Bits(uv[i*2+1]); }
            public bool Equals(Key k){return a==k.a&&b==k.b&&c==k.c&&d==k.d&&e==k.e&&f==k.f&&g==k.g&&h==k.h;}
            public override bool Equals(object value){return value is Key && Equals((Key)value);}
            public override int GetHashCode(){unchecked{int x=17; x=x*31+a.GetHashCode();x=x*31+b.GetHashCode();x=x*31+c.GetHashCode();x=x*31+d.GetHashCode();x=x*31+e.GetHashCode();x=x*31+f.GetHashCode();x=x*31+g.GetHashCode();return x*31+h.GetHashCode();}}
        }
        private static long Bits(double x){return BitConverter.DoubleToInt64Bits(x);}
        private static void Finite(double[] values){foreach(double x in values)if(Double.IsNaN(x)||Double.IsInfinity(x))throw new InvalidDataException("Non-finite tuple value.");}
        internal static Mesh Apply(double[] positions,int[] indices,double[] normals,double[] uv)
        {
            if(positions==null||indices==null||normals==null||uv==null)throw new ArgumentNullException("arrays");
            if(positions.Length==0||positions.Length%3!=0||indices.Length==0||indices.Length%3!=0||normals.Length!=positions.Length||uv.Length!=positions.Length/3*2)throw new InvalidDataException("Invalid mesh layout.");
            int count=positions.Length/3;
            if(count>60000||indices.Length>60000)throw new InvalidDataException("One batch exceeds 20000 triangles / 60000 vertices or corners.");
            Finite(positions);Finite(normals);Finite(uv);
            foreach(int i in indices)if(i<0||i>=count)throw new InvalidDataException("Index out of range.");
            var dictionary=new Dictionary<Key,int>(count);
            int[] remap=new int[count],outputIndices=new int[indices.Length];
            double[] p=new double[positions.Length],n=new double[normals.Length],u=new double[uv.Length];
            int unique=0;
            for(int i=0;i<count;i++)
            {
                Key key=new Key(positions,normals,uv,i);int target;
                if(!dictionary.TryGetValue(key,out target))
                {
                    target=unique++;dictionary.Add(key,target);
                    Array.Copy(positions,i*3,p,target*3,3);Array.Copy(normals,i*3,n,target*3,3);Array.Copy(uv,i*2,u,target*2,2);
                }
                remap[i]=target;
            }
            for(int i=0;i<indices.Length;i++)outputIndices[i]=remap[indices[i]];
            Array.Resize(ref p,unique*3);Array.Resize(ref n,unique*3);Array.Resize(ref u,unique*2);
            return new Mesh{Positions=p,Normals=n,Uv=u,Indices=outputIndices,UniqueVertices=unique};
        }
    }
}
