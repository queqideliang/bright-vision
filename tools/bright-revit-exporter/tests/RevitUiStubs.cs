using System;
using System.Collections;
using System.Collections.Generic;
namespace Autodesk.Revit.ApplicationServices {
 public class Application { public string VersionNumber {get;set;} public Application(){VersionNumber="2020";} }
}
namespace Autodesk.Revit.DB {
 public sealed class ElementId { public int Value; public ElementId(int value) { Value=value; } public override bool Equals(object obj) { var id=obj as ElementId; return id!=null && id.Value==Value; } public override int GetHashCode() { return Value; } public override string ToString(){return Value.ToString(System.Globalization.CultureInfo.InvariantCulture);} }
 public class Element { public string Name {get;set;} public ElementId Id {get;set;} public string UniqueId {get;set;} public bool IsValidObject {get;set;} public Document Document {get;set;} public Element(){IsValidObject=true;} }
 public class View:Element { public bool IsTemplate {get;set;} public bool CanBePrinted {get;set;} public string ViewType {get;set;} }
 public class View3D:View {}
 public class RevitLinkInstance:Element { public Document LinkedDocument; public bool ThrowOnGetDocument; public Document GetLinkDocument(){if(ThrowOnGetDocument)throw new InvalidOperationException("Fixture link document unavailable");return LinkedDocument;} }
 public class Document {
  public string Title {get;set;} public string PathName {get;set;} public bool IsValidObject {get;set;}
  public Autodesk.Revit.ApplicationServices.Application Application {get;set;}
  public Element ProjectInformation {get;set;}
  public List<View> Views=new List<View>(); public List<RevitLinkInstance> Links=new List<RevitLinkInstance>();
  public Dictionary<int,int> ViewCandidateCounts=new Dictionary<int,int>(); public int CandidateCount;
  public bool ThrowOnCount,ThrowOnLinks; public int CountDelayMilliseconds,CountReads,LinkReads;
  public object NativeIdentity=new object();
  public override bool Equals(object obj){var other=obj as Document;return other!=null&&Object.ReferenceEquals(NativeIdentity,other.NativeIdentity);}
  public override int GetHashCode(){return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(NativeIdentity);}
  public Document(){IsValidObject=true;Application=new Autodesk.Revit.ApplicationServices.Application();ProjectInformation=new Element{UniqueId="fixture-project"};}
 }
 public sealed class FilteredElementCollector:IEnumerable,IDisposable {
  Document document; Type type; ElementId viewId;
  // Distinguish drawing-view enumeration from forecast counting.
  public static int Enumerations,CountCalls,LinkEnumerations,ActiveCollectors;
  public static readonly List<int> CountedViews=new List<int>();
  public FilteredElementCollector(Document value){document=value;ActiveCollectors++;}
  public FilteredElementCollector(Document value,ElementId view){document=value;viewId=view;ActiveCollectors++;}
  public FilteredElementCollector OfClass(Type value){type=value;return this;}
  public FilteredElementCollector WhereElementIsNotElementType(){return this;}
  public int GetElementCount(){
   CountCalls++;document.CountReads++;CountedViews.Add(viewId==null?-1:viewId.Value);
   if(document.CountDelayMilliseconds>0)System.Threading.Thread.Sleep(document.CountDelayMilliseconds);
   if(document.ThrowOnCount)throw new InvalidOperationException("Fixture count unavailable");
   int count;return viewId!=null&&document.ViewCandidateCounts.TryGetValue(viewId.Value,out count)?count:document.CandidateCount;
  }
  public IEnumerator GetEnumerator(){
   if(type==typeof(RevitLinkInstance)){LinkEnumerations++;document.LinkReads++;if(document.ThrowOnLinks)throw new InvalidOperationException("Fixture links unavailable");return document.Links.GetEnumerator();}
   Enumerations++;return document.Views.FindAll(view=>type==null||type.IsInstanceOfType(view)).GetEnumerator();
  }
  bool disposed;public void Dispose(){if(!disposed){disposed=true;ActiveCollectors--;}}
 }
}
namespace Autodesk.Revit.UI {
 public class UIDocument { public Autodesk.Revit.DB.Document Document {get;set;} public Autodesk.Revit.DB.View ActiveView {get;set;} }
 public static class TaskDialog { public static void Show(string title,string message) { throw new InvalidOperationException("Unexpected dialog in fixture: "+message); } }
}
