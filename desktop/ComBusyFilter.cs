using System.Runtime.InteropServices;
namespace Studio;
// Retry only an individual COM call that the host explicitly rejected before dispatch.
[ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleMessageFilter
{
    [PreserveSig] int HandleInComingCall(int type,IntPtr task,int ticks,IntPtr info);
    [PreserveSig] int RetryRejectedCall(IntPtr task,int ticks,int reason);
    [PreserveSig] int MessagePending(IntPtr task,int ticks,int kind);
}
internal sealed class ComBusyFilter : IOleMessageFilter, IDisposable
{
    [DllImport("ole32.dll")] static extern int CoRegisterMessageFilter(IOleMessageFilter? value,out IOleMessageFilter? previous);
    private IOleMessageFilter? previous;
    internal static ComBusyFilter? Enter()
    {
        if(Thread.CurrentThread.GetApartmentState()!=ApartmentState.STA)return null;
        var filter=new ComBusyFilter();
        return CoRegisterMessageFilter(filter,out filter.previous)==0?filter:null;
    }
    public int HandleInComingCall(int type,IntPtr task,int ticks,IntPtr info)=>0;
    public int RetryRejectedCall(IntPtr task,int ticks,int reason)=>ticks<4000 && reason is 1 or 2 ? 150 : -1;
    public int MessagePending(IntPtr task,int ticks,int kind)=>2;
    public void Dispose()=>CoRegisterMessageFilter(previous,out _);
}
