using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using BrightVision.Export;
using BrightVision.Revit;

internal static class RevitForecastProbeFixture
{
    internal static void Run(Action<bool,string> check)
    {
        var root = new Document { Title="root", PathName="", CandidateCount=5 };
        var view = new View3D { Id=new ElementId(10), UniqueId="root-view", Document=root };
        root.ViewCandidateCounts.Add(10,5);
        var linked = new Document { Title="linked", PathName="", CandidateCount=10 };
        root.Links.Add(new RevitLinkInstance { LinkedDocument=linked });
        root.Links.Add(new RevitLinkInstance { LinkedDocument=linked });
        int counts = FilteredElementCollector.CountCalls;
        int enumerations = FilteredElementCollector.LinkEnumerations;
        RevitForecastProbe repeated = RevitExportForecast.Capture(root,view);
        check(repeated.CandidateElements==25,"repeated link placements contribute repeated workload");
        check(FilteredElementCollector.CountCalls-counts==2,"same linked document is counted once within one capture");
        check(FilteredElementCollector.LinkEnumerations-enumerations==2,"same linked subtree is enumerated once within one capture");
        check(repeated.HasLinks&&!repeated.IncompleteLinks,"complete linked scope is identified");
        root.Links.Add(new RevitLinkInstance { LinkedDocument=null });
        RevitForecastProbe unloaded = RevitExportForecast.Capture(root,view);
        check(unloaded.CandidateElements==25&&!unloaded.IncompleteLinks&&unloaded.Summary.Contains("未载入"),"unloaded links are explicitly skipped without invented counts");
        linked.Links.Add(new RevitLinkInstance { LinkedDocument=root });
        RevitForecastProbe cycle = RevitExportForecast.Capture(root,view);
        check(cycle.IncompleteLinks&&cycle.CandidateElements<0&&cycle.FailureReason.Contains("循环链接"),"cyclic link graph has an explicit reason and no plausible complete total");
        linked.Links.Clear();root.Links.Clear();
        for(int i=0;i<1000;i++)root.Links.Add(new RevitLinkInstance { LinkedDocument=linked });
        counts=FilteredElementCollector.CountCalls;enumerations=FilteredElementCollector.LinkEnumerations;
        RevitForecastProbe manyPlacements = RevitExportForecast.Capture(root,view);
        check(!manyPlacements.IncompleteLinks&&manyPlacements.CandidateElements==10005,"1000 repeated placements remain available with exact multiplicity");
        check(FilteredElementCollector.CountCalls-counts==2&&FilteredElementCollector.LinkEnumerations-enumerations==2,"1000 placements do not recount or rewalk a completed subtree");
        root.Links.Clear();root.ThrowOnCount=true;
        RevitForecastProbe countFailure=RevitExportForecast.Capture(root,view);
        check(countFailure.CandidateElements<0&&countFailure.FailureReason.Contains("Fixture count unavailable"),"Revit counting error remains unknown and preserves its reason");
        root.ThrowOnCount=false;
        var wrongView=new View3D { Id=new ElementId(10),UniqueId="other-view",Document=linked };
        check(RevitExportForecast.Capture(root,wrongView).CandidateElements<0,"view from another document is rejected");
        ManyDocuments(check); SharedSubtree(check); DeepGraph(check); FailuresAndLimits(check); NativeAliases(check); ColdHost(check);
        check(FilteredElementCollector.ActiveCollectors==0,"all collectors are disposed after successful and failed probe paths");
        RevitForecastProbe probe=RevitExportForecast.Capture(root,view);
        var options=new ExportOptions { View=view,Include2DViews=true,Views2D=new List<ElementId>{new ElementId(12),new ElementId(11)} };
        ExportForecastRequest original=RevitExportForecast.CreateRequest(root,options,probe);
        check(original.ProfileKey.Length==64&&original.DrawingCount==2,"request captures a hashed scope and actual selected DWG count");
        options.Views2D=new List<ElementId>{new ElementId(11),new ElementId(12)};
        check(original.ProfileKey==RevitExportForecast.CreateRequest(root,options,probe).ProfileKey,"DWG selection order does not split equivalent profiles");
        options.Views2D=new List<ElementId>{new ElementId(11)};
        check(original.ProfileKey!=RevitExportForecast.CreateRequest(root,options,probe).ProfileKey,"different drawing selection has a different calibration profile");
        options.Views2D=new List<ElementId>{new ElementId(12),new ElementId(11)};options.ExportScv=true;
        check(original.ProfileKey!=RevitExportForecast.CreateRequest(root,options,probe).ProfileKey,"SCV option has a distinct calibration profile");
        options.ExportScv=false;options.View=new View3D{Id=new ElementId(13),UniqueId="different-view",Document=root};
        check(original.ProfileKey!=RevitExportForecast.CreateRequest(root,options,probe).ProfileKey,"different views do not share calibration");
        options.View=view;
        var otherUnsaved=new Document{Title=root.Title,PathName="",CandidateCount=5};
        check(original.ProfileKey!=RevitExportForecast.CreateRequest(otherUnsaved,options,probe).ProfileKey,"distinct unsaved documents with equal titles do not share history");
        var unavailable=RevitExportForecast.CreateRequest(root,options,cycle);
        var estimate=ExportForecast.Calculate(unavailable,null);
        check(unavailable.UnavailableReason==cycle.FailureReason&&!estimate.IsAvailable&&estimate.BasisText==cycle.FailureReason,"actual probe failure survives request and core estimate without generic replacement");
    }
    private static View3D View(Document document){return new View3D{Id=new ElementId(10),UniqueId="test-view",Document=document};}
    private static RevitLinkInstance Link(Document document){return new RevitLinkInstance{LinkedDocument=document};}
    private static void ManyDocuments(Action<bool,string> check)
    {
        var root=new Document{CandidateCount=5};var view=View(root);
        for(int i=1;i<=21;i++)root.Links.Add(Link(new Document{CandidateCount=i*10}));
        int counts=FilteredElementCollector.CountCalls,enumerations=FilteredElementCollector.LinkEnumerations;
        var result=RevitExportForecast.Capture(root,view);
        check(result.CandidateElements==2315&&!result.IncompleteLinks&&String.IsNullOrEmpty(result.FailureReason),"21 different loaded link documents have a complete candidate total");
        check(FilteredElementCollector.CountCalls-counts==22&&FilteredElementCollector.LinkEnumerations-enumerations==22,"each of 21 link documents is counted and traversed exactly once");
        check(ExportForecast.Calculate(RevitExportForecast.CreateRequest(root,new ExportOptions{View=view},result),null).IsAvailable,"21-link probe produces a usable total-time forecast");
    }
    private static void SharedSubtree(Action<bool,string> check)
    {
        var root=new Document{CandidateCount=5};var left=new Document{CandidateCount=10};var right=new Document{CandidateCount=20};
        var shared=new Document{CandidateCount=3};var leaf=new Document{CandidateCount=7};
        root.Links.Add(Link(left));root.Links.Add(Link(left));root.Links.Add(Link(right));
        left.Links.Add(Link(shared));left.Links.Add(Link(shared));right.Links.Add(Link(shared));
        shared.Links.Add(Link(leaf));shared.Links.Add(Link(null));
        var result=RevitExportForecast.Capture(root,View(root));
        check(result.CandidateElements==95&&!result.IncompleteLinks,"shared nested subtree totals retain both ancestor and child placement multiplicity");
        check(result.Summary.Contains("5 个未载入链接"),"nested unloaded placements are weighted alongside cached subtree totals");
        foreach(var doc in new[]{root,left,right,shared,leaf})check(doc.CountReads==1&&doc.LinkReads==1,"shared subtree native counts and enumeration occur once per document");
    }
    private static void DeepGraph(Action<bool,string> check)
    {
        var root=new Document{CandidateCount=5};var tail=root;
        for(int i=0;i<1024;i++){var child=new Document{CandidateCount=1};tail.Links.Add(Link(child));tail=child;}
        var result=RevitExportForecast.Capture(root,View(root));
        check(result.CandidateElements==1029&&!result.IncompleteLinks,"1024 nested links use an explicit stack without artificial depth cutoff");
    }
    private static void FailuresAndLimits(Action<bool,string> check)
    {
        var root=new Document{CandidateCount=5};var view=View(root);var counted=new Document{CandidateCount=10};var failed=new Document{ThrowOnCount=true};
        root.Links.Add(Link(counted));root.Links.Add(Link(failed));var result=RevitExportForecast.Capture(root,view);
        check(result.CandidateElements<0&&result.IncompleteLinks&&result.LinkedCandidates==10&&result.FailureReason.Contains("Fixture count unavailable"),"one failed linked count invalidates the total without erasing known partial work");
        root.Links.Clear();root.ThrowOnLinks=true;result=RevitExportForecast.Capture(root,view);
        check(result.CandidateElements<0&&result.IncompleteLinks&&result.FailureReason.Contains("Fixture links unavailable"),"link enumeration exception cannot become a known zero-link model");
        root.ThrowOnLinks=false;root.Links.Add(new RevitLinkInstance{ThrowOnGetDocument=true});result=RevitExportForecast.Capture(root,view);
        check(result.CandidateElements<0&&result.FailureReason.Contains("Fixture link document unavailable"),"GetLinkDocument exception remains explicit");
        root.Links.Clear();root.Links.Add(Link(new Document{IsValidObject=false}));result=RevitExportForecast.Capture(root,view);
        check(result.CandidateElements<0&&result.FailureReason.Contains("文档无效"),"invalid loaded document is not silently treated as an unloaded link");
        root.Links.Clear();root.Links.Add(new RevitLinkInstance{IsValidObject=false});result=RevitExportForecast.Capture(root,view);
        check(result.CandidateElements<0&&result.FailureReason.Contains("实例不可读取"),"invalid link instance is explicit");
        root.Links.Clear();root.Links.Add(Link(new Document{CandidateCount=-1}));result=RevitExportForecast.Capture(root,view);
        check(result.CandidateElements<0&&result.FailureReason.Contains("无效候选数量"),"negative native count is rejected");
        root.CandidateCount=(int)ExportForecast.MaximumCandidateElements-2;root.Links.Clear();root.Links.Add(Link(new Document{CandidateCount=2}));
        check(RevitExportForecast.Capture(root,view).CandidateElements==ExportForecast.MaximumCandidateElements,"total candidate upper boundary remains exact");
        root.Links.Add(Link(new Document{CandidateCount=1}));result=RevitExportForecast.Capture(root,view);
        check(result.CandidateElements<0&&result.IncompleteLinks&&result.FailureReason.Contains("超过当前预估范围"),"aggregate candidate overflow is unavailable rather than truncated");
        root.CandidateCount=5;root.Links.Clear();root.Links.Add(Link(new Document{CandidateCount=Int32.MaxValue}));result=RevitExportForecast.Capture(root,view);
        check(result.CandidateElements<0&&result.FailureReason.Contains("超过当前预估范围"),"oversized single linked native count is guarded before expansion");
        root.Links.Clear();root.CandidateCount=Int32.MaxValue;result=RevitExportForecast.Capture(root,view);
        check(result.CandidateElements<0&&result.FailureReason.Contains("超过当前预估范围"),"oversized host native count is guarded");
        view.IsTemplate=true;check(RevitExportForecast.Capture(root,view).CandidateElements<0,"template view is rejected");view.IsTemplate=false;view.IsValidObject=false;
        check(RevitExportForecast.Capture(root,view).CandidateElements<0,"invalid view is rejected");
        check(RevitExportForecast.Capture(null,null).CandidateElements<0,"missing document and view are rejected");
        var empty=new Document{CandidateCount=0};check(RevitExportForecast.Capture(empty,View(empty)).CandidateElements==0,"known empty model remains distinct from failed counting");
    }
    private static void NativeAliases(Action<bool,string> check)
    {
        var root=new Document{CandidateCount=5};var first=new Document{CandidateCount=10};var alias=new Document{CandidateCount=10,NativeIdentity=first.NativeIdentity};
        root.Links.Add(Link(first));root.Links.Add(Link(alias));var result=RevitExportForecast.Capture(root,View(root));
        check(result.CandidateElements==25&&first.CountReads==1&&alias.CountReads==0&&alias.LinkReads==0,"native-equal document wrappers share cached counts and complete subtree totals");
        var hostAlias=new Document{NativeIdentity=root.NativeIdentity};first.Links.Add(Link(hostAlias));result=RevitExportForecast.Capture(root,View(root));
        check(result.CandidateElements<0&&result.FailureReason.Contains("循环链接"),"cycle detection also uses native document equality");
        root.Links.Clear();var equivalentView=View(hostAlias);check(RevitExportForecast.Capture(root,equivalentView).CandidateElements==5,"view owning a native-equal document wrapper is accepted");
    }
    private static void ColdHost(Action<bool,string> check)
    {
        var root=new Document{CandidateCount=5,CountDelayMilliseconds=2100};root.Links.Add(Link(new Document{CandidateCount=10}));
        var result=RevitExportForecast.Capture(root,View(root));
        check(result.CandidateElements==15&&!result.IncompleteLinks,"host count taking over two seconds cannot exhaust a separate link budget or suppress forecast");
    }
}
