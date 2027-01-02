using System;
using System.Collections.Generic;
using System.Linq;
using Opc.Ua;
using Opc.Ua.Server;
using Point = ModbusOpcServer.CalculationEngine.HistoricPoint;

namespace ModbusOpcServer;

internal sealed partial class TagNodeManager
{
    private readonly Dictionary<NodeId,string> historical=new();

    private sealed class HistoryPage : IHistoryContinuationPoint
    {
        public Guid Id { get; set; }
        public void Dispose(){ Values=null; }
        internal NodeId Session,Node;
        internal string User;
        internal DateTime Expires;
        internal Point[] Values;
        internal int Position,Size;
    }

    private bool TakePage(ServerSystemContext context,HistoryReadValueId id,out HistoryPage page)
    {
        page=context.OperationContext.Session.ContinuationPoints.RestoreHistory(id.ContinuationPoint) as HistoryPage;
        return page!=null && page.Session.Equals(context.SessionId.GetValueOrDefault()) &&
            page.Node==id.NodeId && page.User==context.UserId && page.Expires>DateTime.UtcNow;
    }

    protected override void HistoryReleaseContinuationPoints(ServerSystemContext context,
        ArrayOf<HistoryReadValueId> nodes,IList<ServiceResult> errors,List<NodeHandle> handles,IDictionary<NodeId,NodeState> cache)
    {
        foreach(var h in handles)
            errors[h.Index]=TakePage(context,nodes[h.Index],out _)?ServiceResult.Good:StatusCodes.BadContinuationPointInvalid;
    }

    internal static Point[] SelectHistory(Point[] source,DateTime start,DateTime end,bool bounds)
    {
        bool reverse=start==DateTime.MinValue || end!=DateTime.MinValue && start>end;
        var low=reverse && start!=DateTime.MinValue?end:start;
        var high=reverse && start!=DateTime.MinValue?start:end;
        var points=new List<Point>();
        if(bounds && low!=DateTime.MinValue && !source.Any(p=>p.Time==low)){
            var before=source.LastOrDefault(p=>p.Time<low);
            points.Add(before.Time==default?new Point(low,null,StatusCodes.BadBoundNotFound):before);
        }
        foreach(var p in source)
            if(p.Time>=low && (high==DateTime.MinValue || p.Time<=high))points.Add(p);
        if(bounds && high!=DateTime.MinValue && !source.Any(p=>p.Time==high)){
            var after=source.FirstOrDefault(p=>p.Time>high);
            points.Add(after.Time==default?new Point(high,null,StatusCodes.BadBoundNotFound):after);
        }
        if(reverse)points.Reverse();
        return points.ToArray();
    }

    private static DataValue ToSample(Point p,TimestampsToReturn timestamps)
    {
            return new DataValue(p.Value.HasValue?Variant.From(p.Value.Value):default,p.Quality,
                timestamps is TimestampsToReturn.Both or TimestampsToReturn.Source?p.Time:DateTime.MinValue,
                timestamps is TimestampsToReturn.Both or TimestampsToReturn.Server?p.Time:DateTime.MinValue);
    }

    protected override void HistoryReadRawModified(ServerSystemContext context,ReadRawModifiedDetails details,
        TimestampsToReturn timestamps,ArrayOf<HistoryReadValueId> nodes,IList<HistoryReadResult> results,
        IList<ServiceResult> errors,List<NodeHandle> handles,IDictionary<NodeId,NodeState> cache)
    {
        foreach(var handle in handles)
        {
            int i=handle.Index;
            var result=results[i]=new HistoryReadResult();
            var id=nodes[i];
            var code=ReadPage(context,details,timestamps,id,result);
            result.StatusCode=code;
            errors[i]=StatusCode.IsGood(code)?ServiceResult.Good:new ServiceResult(code);
        }
    }

    protected override void HistoryReadProcessed(ServerSystemContext context,ReadProcessedDetails details,
        TimestampsToReturn timestamps,ArrayOf<HistoryReadValueId> nodes,IList<HistoryReadResult> results,
        IList<ServiceResult> errors,List<NodeHandle> handles,IDictionary<NodeId,NodeState> cache)
    {
        foreach(var handle in handles){
            int i=handle.Index;
            var result=results[i]=new HistoryReadResult();
            var code=Aggregate(context,details,timestamps,nodes[i],i,result);
            result.StatusCode=code;
            errors[i]=StatusCode.IsGood(code)?ServiceResult.Good:new ServiceResult(code);
        }
    }

    private StatusCode Aggregate(ServerSystemContext context,ReadProcessedDetails details,TimestampsToReturn timestamps,
        HistoryReadValueId id,int index,HistoryReadResult result)
    {
        if(!historical.TryGetValue(id.NodeId,out string name))return StatusCodes.BadHistoryOperationUnsupported;
        if(accounts.Required && devices.Any(d=>d.Tags.Any(t=>accounts.Right(context.UserId,d.Name,t.Table??"")==UaRight.Deny)))
            return StatusCodes.BadUserAccessDenied;
        if(id.ContinuationPoint.Length>0)return StatusCodes.BadContinuationPointInvalid;
        if(!string.IsNullOrEmpty(id.IndexRange))return StatusCodes.BadIndexRangeNoData;
        if(!id.DataEncoding.IsNull)return StatusCodes.BadDataEncodingUnsupported;
        if(index>=details.AggregateType.Count)return StatusCodes.BadAggregateListMismatch;
        var type=details.AggregateType[index];
        bool min=type==ObjectIds.AggregateFunction_Minimum,max=type==ObjectIds.AggregateFunction_Maximum;
        bool range=type==ObjectIds.AggregateFunction_Range;
        if(!min&&!max&&!range&&type!=ObjectIds.AggregateFunction_Average)return StatusCodes.BadAggregateNotSupported;
        DateTime start=(DateTime)details.StartTime,end=(DateTime)details.EndTime;
        double interval=details.ProcessingInterval;
        if(start>=end || start<=DateTime.FromFileTimeUtc(0)||!(interval>=1&&interval<=TimeSpan.FromDays(3650).TotalMilliseconds))
            return StatusCodes.BadInvalidArgument;
        long step=(long)Math.Round(interval*TimeSpan.TicksPerMillisecond);
        if((end-start).Ticks>step*512)return StatusCodes.BadTooManyOperations;
        var source=calculations.History(name);
        var values=new List<DataValue>();
        int pos=0;
        while(pos<source.Length&&source[pos].Time<start)pos++;
        for(var time=start;time<end;){
            var next=time.AddTicks(Math.Min(step,(end-time).Ticks));
            int count=0;double total=0,lo=double.PositiveInfinity,hi=double.NegativeInfinity;bool bad=false;
            while(pos<source.Length&&source[pos].Time<next){
                var p=source[pos++];
                if(!p.Value.HasValue||!StatusCode.IsGood(p.Quality)){bad=true;continue;}
                double x=p.Value.Value;
                count++;lo=Math.Min(lo,x);hi=Math.Max(hi,x);
                total=count==1?x:min?Math.Min(x,total):max?Math.Max(x,total):total*((count-1d)/count)+x/count;
            }
            if(range&&count>0){total=hi-lo;if(!TagProcessing.Finite(total)){count=0;bad=true;}}
            var quality=count==0?StatusCodes.BadNoData:bad?StatusCodes.UncertainDataSubNormal:StatusCodes.Good;
            values.Add(ToSample(new Point(time,count==0?(double?)null:total,quality),timestamps));
            time=next;
        }
        result.HistoryData=new ExtensionObject(new HistoryData{DataValues=values.ToArray()});
        return StatusCodes.Good;
    }

    private StatusCode ReadPage(ServerSystemContext context,ReadRawModifiedDetails details,TimestampsToReturn timestamps,
        HistoryReadValueId id,HistoryReadResult result)
    {
        if(!historical.TryGetValue(id.NodeId,out string name))return StatusCodes.BadHistoryOperationUnsupported;
        if(accounts.Required && devices.Any(d=>d.Tags.Any(t=>accounts.Right(context.UserId,d.Name,t.Table??"")==UaRight.Deny)))
            return StatusCodes.BadUserAccessDenied;
        if(details.IsReadModified)return StatusCodes.BadHistoryOperationUnsupported;
        if(!string.IsNullOrEmpty(id.IndexRange))return StatusCodes.BadIndexRangeNoData;
        if(!id.DataEncoding.IsNull)return StatusCodes.BadDataEncodingUnsupported;
        DateTime start=(DateTime)details.StartTime,end=(DateTime)details.EndTime;
        if(start<=DateTime.FromFileTimeUtc(0))start=DateTime.MinValue;
        if(end<=DateTime.FromFileTimeUtc(0))end=DateTime.MinValue;
        if((start==DateTime.MinValue || end==DateTime.MinValue) && (details.NumValuesPerNode==0 || start==end))
            return StatusCodes.BadInvalidArgument;
        HistoryPage page;
        if(id.ContinuationPoint.Length>0)
        {
            if(!TakePage(context,id,out page))return StatusCodes.BadContinuationPointInvalid;
        }
        else
        {
            page=new HistoryPage{Session=context.SessionId.GetValueOrDefault(),User=context.UserId,Node=id.NodeId,
                Size=details.NumValuesPerNode==0?512:(int)Math.Min(512u,details.NumValuesPerNode),
                Values=SelectHistory(calculations.History(name),start,end,details.ReturnBounds)};
            if(start==DateTime.MinValue || end==DateTime.MinValue)
                Array.Resize(ref page.Values,(int)Math.Min((uint)page.Values.Length,details.NumValuesPerNode));
        }
        var values=new DataValue[Math.Min(page.Size,page.Values.Length-page.Position)];
        for(int j=0;j<values.Length;j++)values[j]=ToSample(page.Values[page.Position+j],timestamps);
        page.Position+=values.Length;
        if(page.Position<page.Values.Length)
        {
            page.Expires=DateTime.UtcNow.AddMinutes(2);
            page.Id=Guid.NewGuid();
            result.ContinuationPoint=new ByteString(page.Id.ToByteArray());
            context.OperationContext.Session.ContinuationPoints.SaveHistory(page);
        }
        result.HistoryData=new ExtensionObject(new HistoryData{DataValues=values});
        return values.Length==0?StatusCodes.GoodNoData:StatusCodes.Good;
    }
}
