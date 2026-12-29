using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Security.Cryptography;
using System.Threading;
using System.Collections.Concurrent;

// One Mac, one Quest. File reads and socket I/O stay off the Unity frame thread.
// HMAC authenticates each direction and binds requests to this connection and sequence.
internal sealed class QuestStudyLink : IDisposable
{
    readonly TcpListener listener = new TcpListener(IPAddress.Any, 47931);
    readonly ConcurrentQueue<string> commands = new ConcurrentQueue<string>();
    readonly Thread worker;
    volatile bool closing;
    volatile TcpClient peer;
    string owner; // first computer to talk to us; others are refused until the app restarts
    long lastBeat;
    public volatile string State = "{}", LogStem;
    // No pairing code: whoever reaches this port can drive the study. The console uses the same fixed key.
    public const string Code = "000000";
    public volatile string Address = "Checking Wi-Fi";
    public bool Connected => DateTime.UtcNow.Ticks - Interlocked.Read(ref lastBeat) < TimeSpan.TicksPerSecond * 2;
    public bool Read(out string action) => commands.TryDequeue(out action);
    public QuestStudyLink()
    {
        listener.Start(1);
        worker = new Thread(Serve) { IsBackground = true };
        worker.Start();
    }
    public void Dispose()
    {
        closing = true;
        listener.Stop();
        try { peer?.Close(); } catch (ObjectDisposedException) { }
    }
    void Serve()
    {
        try
        {
            using (var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                // Select the outbound interface without sending a packet.
                sock.Connect("192.0.2.1", 9);
                Address = ((IPEndPoint)sock.LocalEndPoint).Address.ToString();
            }
        }
        catch { Address = "See Quest Wi-Fi settings for IP"; }
        while (!closing)
        {
            try
            {
                using (var client = listener.AcceptTcpClient())
                {
                    peer = client;
                    if (closing) return;
                    string from = ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString();
                    if (owner != null && owner != from) continue;
                    client.NoDelay = true;
                    client.ReceiveTimeout = client.SendTimeout = 1800;
                    using (var stream = client.GetStream()) Exchange(stream);
                }
            }
            catch (Exception) { if (!closing) Thread.Sleep(150); }
            finally
            {
                peer = null;
                if (Interlocked.Exchange(ref lastBeat, 0) != 0)
                {
                    while (commands.TryDequeue(out _)) { }
                    commands.Enqueue("stop");
                }
            }
        }
    }
    static string Sign(string key, string message)
    {
        using (var h = new HMACSHA256(Encoding.ASCII.GetBytes(key)))
            return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(message)));
    }
    static bool Equal(string a,string b)
    {
        if (a.Length != b.Length) return false;
        int diff = 0;
        for (int i=0;i<a.Length;i++) diff |= a[i]^b[i];
        return diff == 0;
    }
    static readonly string[] suffix = { "_frames.csv", "_trials.csv", "_questionnaire.csv", "_events.csv" };
    void Exchange(Stream stream)
    {
        string nonce = Guid.NewGuid().ToString("N");
        var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        writer.WriteLine(nonce);
        byte[] request = new byte[512], data = new byte[32768];
        for (int seq=0;!closing;seq++)
        {
            int n=0, c;
            while ((c=stream.ReadByte()) != 10)
            {
                if (c<0 || n==request.Length) return;
                request[n++]=(byte)c;
            }
            string line = Encoding.ASCII.GetString(request,0,n);
            int split = line.IndexOf(' ');
            if (split != 44) return;
            string body=line.Substring(split+1), context=nonce+":"+seq+":";
            if (!Equal(line.Substring(0,split),Sign(Code,context+"M:"+body))) { Thread.Sleep(1000); return; }
            string[] f=body.Split('|');
            if (f.Length!=4 || !int.TryParse(f[1],out int index) || index<0 || index>=4 ||
                !long.TryParse(f[2],out long offset) || offset<0) return;
            Interlocked.Exchange(ref lastBeat,DateTime.UtcNow.Ticks);
            if (owner == null) owner = ((IPEndPoint)peer.Client.RemoteEndPoint).Address.ToString();
            if (f[0]=="stop")
            {
                while(commands.TryDequeue(out _)) { }
                commands.Enqueue("stop");
            }
            else if (f[0]!="" && commands.IsEmpty) commands.Enqueue(f[0]);
            string stem=LogStem, name=stem==null ? "" : Path.GetFileName(stem);
            int bytes=0;
            long size=0;
            if (name!="" && name==f[3])
            {
                using (var file=new FileStream(stem+suffix[index],FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
                {
                    size=file.Length;
                    if (offset<=size) { file.Position=offset; bytes=file.Read(data,0,data.Length); }
                }
            }
            string result=name+"|"+size+"|"+Convert.ToBase64String(data,0,bytes)+"|"+State;
            writer.WriteLine(Sign(Code,context+"Q:"+result)+" "+result);
        }
    }
}
