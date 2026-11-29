using Vzihk.Prediction;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;

static void Check(bool ok,string name) {if(!ok)throw new Exception("FAIL "+name);Console.WriteLine("PASS "+name);}
static byte[] Flip(byte[] p,int i) {var c=(byte[])p.Clone();c[i]^=1;return c;}

if(ProxyCommands.TryRun(args)) return;
if(args.Contains("--demo")) { RunDemo(args); return; }
Check(SecurityDemo.Run().Passed,"same crypto demo used by Unity passes");
using var a=new EphemeralKey();using var b=new EphemeralKey();
var id=PacketCrypto.RandomBytes(16);
var ka=PacketCrypto.DeriveSessionKeys(a,b.PublicKey,id,a.PublicKey,b.PublicKey);
var kb=PacketCrypto.DeriveSessionKeys(b,a.PublicKey,id,a.PublicKey,b.PublicKey);
Check(ka.SequenceEqual(kb),"X25519 and HKDF agree");
Check(!ka.Take(32).SequenceEqual(ka.Skip(32)),"independent directional keys");
bool invalid=false;try { a.Agree(new byte[32]); } catch(Exception) {invalid=true;}
Check(invalid,"low-order X25519 key rejected");
var marker=Encoding.UTF8.GetBytes("VZIHK NITRO throttle=1 lap=5");var aad=new byte[]{11,0,0,1};
var cipher=PacketCrypto.EncryptAES(ka.Take(32).ToArray(),1,marker,aad);
Check(PacketCrypto.DecryptAES(kb.Take(32).ToArray(),cipher,aad,out var plain)&&plain.SequenceEqual(marker),"AES-256-GCM roundtrip");
Check(!PacketCrypto.DecryptAES(kb.Take(32).ToArray(),Flip(cipher,15),aad,out plain)&&plain==null,"ciphertext tamper rejected, no plaintext released");
Check(!PacketCrypto.DecryptAES(kb.Take(32).ToArray(),cipher,Flip(aad,0),out plain),"AAD tamper rejected");
Check(!PacketCrypto.DecryptAES(new byte[32],cipher,aad,out plain),"wrong key rejected");
var empty=PacketCrypto.EncryptAES(new byte[32],1,Array.Empty<byte>(),aad);
Check(PacketCrypto.DecryptAES(new byte[32],empty,aad,out plain)&&plain.Length==0,"empty payload authenticated");
// Independent implementation in the OS/.NET runtime verifies the library output.
using(var native=new AesGcm(ka.Take(32).ToArray(),16))
{
 var outBytes=new byte[marker.Length];native.Decrypt(cipher.AsSpan(0,12),cipher.AsSpan(12,marker.Length),cipher.AsSpan(12+marker.Length,16),outBytes,aad);
 Check(outBytes.SequenceEqual(marker),"AES-GCM interoperates with independent .NET implementation");
}
using var tx=new SecureSession(id,ka,false);using var rx=new SecureSession(id,kb,true);
var one=tx.Seal(marker);var two=tx.Seal(marker);var three=tx.Seal(marker);
Check(rx.Open(three,out plain,out _)&&rx.Open(one,out plain,out _)&&rx.Open(two,out plain,out _),"reordered UDP packets accepted once");
Check(!rx.Open(one,out plain,out var reason)&&reason=="replay","duplicate ciphertext rejected");
var fresh=tx.Seal(marker);Check(!rx.Open(Flip(fresh,26),out plain,out _),"forged high counter rejected");
Check(rx.Open(fresh,out plain,out _),"forged counter cannot poison replay window");
Check(!rx.Open(Flip(tx.Seal(marker),4),out plain,out _),"header length tamper rejected");
var nonceA=one.Skip(22).Take(12);var nonceB=two.Skip(22).Take(12);
Check(!nonceA.SequenceEqual(nonceB),"every transmission uses a fresh nonce");
for(int i=0;i<65;i++)CheckOpen(rx,tx.Seal(marker));
Check(!rx.Open(three,out plain,out reason)&&reason=="replay","packets older than replay window rejected");
Check(!rx.Open(tx.Seal(marker).Take(30).ToArray(),out plain,out _),"truncated packet rejected");
Check(tx.Seal(new byte[1150]).Length==1200,"maximum encrypted datagram fits 1200-byte budget");

// Simulated wire tests: loss of first ServerHello and a tampering/replay proxy.
var client=new SecureDatagrams(false);var server=new SecureDatagrams(true);
var clientEp=new IPEndPoint(IPAddress.Loopback,40001);var serverEp=new IPEndPoint(IPAddress.Loopback,40002);
var toServer=new Queue<byte[]>();var toClient=new Queue<byte[]>();bool dropHello=true;int applied=0;
client.SendWire=(p,ep,w)=>toServer.Enqueue(p);
server.SendWire=(p,ep,w)=>{if(p[3]==12&&dropHello){dropHello=false;return;}toClient.Enqueue(p);};
server.Deliver=(p,ep)=>applied++;
client.Send(marker,serverEp,0);
while(toServer.Count>0)server.Receive(toServer.Dequeue(),clientEp,0);
client.Pump(.6);while(toServer.Count>0)server.Receive(toServer.Dequeue(),clientEp,.6);
while(toClient.Count>0)client.Receive(toClient.Dequeue(),serverEp,.6);
var command=toServer.Dequeue();server.Receive(Flip(command,command.Length-1),clientEp,.6);server.Receive(command,clientEp,.6);server.Receive(command,clientEp,.6);
Check(applied==1&&server.Counters.AuthRejected==1&&server.Counters.ReplayRejected==1,"lost handshake recovered; proxy tamper and replay rejected");
server.Receive(RaceProtocol.Encode(RacePacket.Join,w=>w.U64(1)),clientEp,.6);
Check(applied==1,"plaintext gameplay cannot downgrade secure server");
client.Dispose();server.Dispose();

// Real UDP: the exact Unity RaceHost/PredictedRacer classes, including movement and world ACKs.
using(var host=new RaceHost(0))using(var racer=new PredictedRacer("127.0.0.1",host.Port))
{
 var clock=Stopwatch.StartNew();double next=0;
 while(clock.Elapsed.TotalSeconds<2.5)
 {
  var now=clock.Elapsed.TotalSeconds;host.Pump(now);racer.Pump(now);
  if(now>=next){host.Tick(default);racer.Tick(new RiderInput{Throttle=1});next+=1.0/30;}
  Thread.Sleep(1);
 }
 Check(racer.Connected&&racer.PlayerId==2,"real encrypted UDP race connects");
 Check(racer.Authoritative.Speed>0&&racer.World.Actors.Count>0,"movement and practice-5 replication work through encryption");
 Check(host.Security.DecryptedReceived>0&&racer.Security.DecryptedReceived>0,"both directions encrypted");
}
Console.WriteLine("ALL SECURITY CHECKS PASSED");

static void CheckOpen(SecureSession rx,byte[] p){if(!rx.Open(p,out _,out _))throw new Exception("receive window");}
static void RunDemo(string[] args)
{
 bool encrypted=!args.Contains("--plaintext");int port=11006;
 var folder=args.SkipWhile(s=>s!="--output").Skip(1).FirstOrDefault()??"evidence";
 Directory.CreateDirectory(folder);
 using var server=new SimulatedUdp(port,true,encrypted);using var client=new SimulatedUdp(0,false,encrypted);
 var endpoint=new IPEndPoint(IPAddress.Loopback,port);var clock=Stopwatch.StartNew();int received=0;
 var marker=Encoding.ASCII.GetBytes("VZIHK NITRO throttle=1 lap=5");
 var events=new List<string>();
 var datagrams=new List<object>();
 client.DatagramObserved=(sent,data,ep)=>datagrams.Add(new {direction=sent?"send":"receive",length=data.Length,hex=Convert.ToHexString(data),contains_marker=Encoding.ASCII.GetString(data).Contains("VZIHK NITRO")});
 server.Received=(data,ep)=>{received++;server.Send(data,ep,clock.Elapsed.TotalSeconds);};
 client.Received=(data,ep)=>events.Add("echo "+Encoding.ASCII.GetString(data));
 double next=0;
 while(clock.Elapsed.TotalSeconds<5)
 {
  double now=clock.Elapsed.TotalSeconds;server.Pump(now);client.Pump(now);
  if(now>=next){client.Send(marker,endpoint,now);next+=.5;}
  Thread.Sleep(2);
 }
 var summary=$"Mode={(encrypted?"AES-256-GCM":"PLAINTEXT LOOPBACK DEMO")} server_received={received} echoes={events.Count} auth_rejected={server.Security.AuthRejected} replay_rejected={server.Security.ReplayRejected}";
 File.WriteAllLines(Path.Combine(folder,encrypted?"encrypted-run.txt":"plaintext-run.txt"),new[]{summary}.Concat(events));Console.WriteLine(summary);
 File.WriteAllText(Path.Combine(folder,encrypted?"encrypted-datagrams.json":"plaintext-datagrams.json"),JsonSerializer.Serialize(datagrams,new JsonSerializerOptions{WriteIndented=true}));
 if(received<5||events.Count<5)throw new Exception("UDP demo failed");
}
