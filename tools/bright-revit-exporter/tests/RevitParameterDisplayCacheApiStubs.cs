// Test-only API substitutes; never included in the plugin build.
using System;
namespace Autodesk.Revit.DB
{
    public sealed class Document
    {
        private readonly int identity;
        public string SavedPath = "same-saved-project.rvt";
        public Document(int identity) { this.identity = identity; }
        public override bool Equals(object value) { var other = value as Document; return other != null && identity == other.identity; }
        public override int GetHashCode() { return 17; } // Exercise colliding hashes and Equals wrappers.
    }
    public sealed class ElementId
    {
        private readonly long value;
        public ElementId(long value) { this.value = value; }
        public long Value { get { return value; } }
        public int IntegerValue { get { return checked((int)value); } }
    }
    public sealed class FormatOptions : IDisposable
    {
        public bool Default = true, ThrowRead, ThrowDispose, Disposed;
        public bool UseDefault { get { if (ThrowRead) throw new InvalidOperationException("format query"); return Default; } }
        public void Dispose() { Disposed = true; if (ThrowDispose) throw new InvalidOperationException("format dispose"); }
    }
    public sealed class Element
    {
        public Document Doc;
        public ElementId Type = new ElementId(1);
        public bool ThrowDocument, ThrowType;
        public int DocumentReads, TypeReads, FormatQueries;
        public Func<ElementId, FormatOptions> Query;
        public Document Document { get { DocumentReads++; if (ThrowDocument) throw new InvalidOperationException("doc"); return Doc; } }
        public ElementId GetTypeId() { TypeReads++; if (ThrowType) throw new InvalidOperationException("type"); return Type; }
        public FormatOptions GetParameterFormatOptions(ElementId id)
        { FormatQueries++; return Query == null ? new FormatOptions() : Query(id); }
    }
    public sealed class Parameter
    {
        public double Raw;
        public string Display;
        public int RawReads, FormatCalls;
        public bool ThrowFormat;
        public bool Assigned = true, ThrowHasValue;
        public Func<string> Formatter;
        public bool HasValue { get { if (ThrowHasValue) throw new InvalidOperationException("assignment state"); return Assigned; } }
        public double AsDouble() { RawReads++; return Raw; }
        public string AsValueString() { FormatCalls++; if (ThrowFormat) throw new InvalidOperationException("original formatter failed"); return Formatter == null ? Display : Formatter(); }
    }
}
