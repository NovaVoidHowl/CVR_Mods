using System.Reflection;
using ABI_RC.Systems.OSC.Modules;
using LucHeart.CoreOSC;
using uk.novavoidhowl.dev.cvrmods.DataFeed.Services;

static void Check(bool ok, string label)
{
  if (!ok)
    throw new Exception(label);
}

using var reader = new OSCParameterDataReader();
#if FIELD
int early = 0, late = 0;
OSCAvatarModule.OnIncomingFaceTrackingOSCParameter += (_, _) => early++;
#endif
reader.Initialize();
reader.Initialize();
#if FIELD
OSCAvatarModule.OnIncomingFaceTrackingOSCParameter += (_, _) => late++;
#endif
dynamic Face() => reader.NativeFaceTracking;
var prefix = HarmonyLib.AccessTools.Method(typeof(OSCParameterDataReader), "HandleIncomingPrefix");
var postfix = HarmonyLib.AccessTools.Method(typeof(OSCParameterDataReader), "HandleIncomingPostfix");
object Capture(string name = "JawOpen")
{
  object[] values = { new OscMessage { Address = "/avatar/parameters/" + name }, null };
  prefix.Invoke(null, values);
  return values[1];
}

postfix.Invoke(null, new[] { (object)true, Capture() });
Check(Face().callbackCount == 0 && reader.KnownParameterCount == 0, "acceptance alone");
reader.UpdateOSCParameterState();
OSCAvatarModule.Face();
#if UNSUPPORTED
Check(!Face().subscribed && Face().callbackCount == 0 && MelonLoader.MelonLogger.Warned, "unsupported");
Check(Face().reason == "unsupportedMember" && Face().signature.Contains("Double"), "safe signature");
#else
Check(Face().subscribed && Face().callbackCount == 1 && reader.UpdateOSCParameterState(), "one callback");
Check(Face().reason == null && Face().signature.Contains("OnIncomingFaceTrackingOSCParameter"), "diagnostics");
#if FIELD || INT_EVENT
Check(Face().lastUpdate.id == 42 && Face().lastUpdate.name == null && Face().lastUpdate.value == 1f, "raw id");
#else
Check(Face().lastUpdate.name == "JawOpen" && Face().lastUpdate.value == 1f, "payload");
#endif
#endif
Check(!reader.RecentMessages.Single().AppliedToAvatar && reader.KnownParameterCount == 0, "face only");
OSCAvatarModule.Animator();
Check(reader.KnownParameterCount == 1 && reader.RecentMessages.Single().AppliedToAvatar, "animator");
var pending = Capture();
reader.Clear();
postfix.Invoke(null, new[] { (object)true, pending });
Check(Face().callbackCount == 0 && Face().lastUpdate == null && reader.RecentMessageCount == 0, "reset");
postfix.Invoke(null, new[] { (object)false, Capture() });
OSCAvatarModule.Animator();
Check(!reader.RecentMessages.Single().AppliedToAvatar, "rejected");
reader.Clear();
postfix.Invoke(null, new[] { (object)true, Capture() });
Thread.Sleep(1100);
OSCAvatarModule.Animator();
Check(!reader.RecentMessages.Single().AppliedToAvatar, "expired");
reader.Dispose();
#if FIELD
Check(OSCAvatarModule.OnIncomingFaceTrackingOSCParameter.GetInvocationList().Length == 2, "only ours removed");
OSCAvatarModule.Face();
Check(early == 2 && late == 2 && Face().callbackCount == 0, "preserve both listeners");
reader.Initialize();
OSCAvatarModule.Face();
Check(Face().callbackCount == 1 && early == 3 && late == 3, "reattach once");
reader.Dispose();
#else
Check(!OSCAvatarModule.Listening, "unsubscribed");
#endif
#if FIELD || INT_EVENT
reader.Initialize();
reader.Clear();
reader.Configure(0, false, 128);
var nested = Capture("group/JawOpen");
OSCAvatarModule.Face(-17);
var time = Face().lastUpdate.observedAt;
Check(Face().lastUpdate.name == null, "unknown before postfix");
postfix.Invoke(null, new[] { (object)true, nested });
Check(Face().lastUpdate.name == "JawOpen" && Face().lastUpdate.id == -17, "exact segment");
Check(Face().callbackCount == 1 && Face().lastUpdate.observedAt == time, "same callback");
postfix.Invoke(null, new[] { (object)true, Capture("other/JawOpen") });
OSCAvatarModule.Face(-17);
Check(Face().lastUpdate.name == "JawOpen" && reader.RecentMessageCount == 0, "postfix first");
Check(reader.KnownParameterCount == 0, "no animator evidence");
postfix.Invoke(null, new[] { (object)true, Capture("Collision") });
postfix.Invoke(null, new[] { (object)true, Capture() });
Check(Face().lastUpdate.name == null, "collision stays ambiguous");
reader.Clear();
postfix.Invoke(null, new[] { (object)true, Capture() });
reader.Clear();
postfix.Invoke(null, new[] { (object)true, nested });
OSCAvatarModule.Face(-17);
Check(Face().lastUpdate.name == null, "no cross-avatar matches");
#endif
Console.WriteLine("OSC reader checks passed");

namespace UnityEngine
{
  public static class Animator
  {
    public static int StringToHash(string name) => name is "JawOpen" or "Collision" ? -17 : 99;
  }
}

namespace ABI_RC.Systems.OSC.Modules
{
  public class OSCAvatarModule
  {
    public static event Action<string, float> OnIncomingAvatarFloatOSCParameter;
    public static event Action<string, int> OnIncomingAvatarIntOSCParameter;
    public static event Action<string, bool> OnIncomingAvatarBoolOSCParameter;
    public static event Action<string> OnIncomingAvatarNullOSCParameter;
#if FIELD
    public static Action<int, float> OnIncomingFaceTrackingOSCParameter;
#elif INT_EVENT
    public static event Action<int, float> OnIncomingFaceTrackingOSCParameter;
#elif ENUM_EVENT
    public enum ExpressionId { JawOpen }
    public static event Action<ExpressionId, float> OnIncomingFaceTrackingOSCParameter;
#elif UNSUPPORTED
    public static event Action<string, double> OnIncomingFaceTrackingOSCParameter;
#else
    public static event Action<string, float> OnIncomingFaceTrackingOSCParameter;
#endif
    public static bool Listening => OnIncomingFaceTrackingOSCParameter != null;
#if FIELD || INT_EVENT
    public static void Face(int id = 42) => OnIncomingFaceTrackingOSCParameter?.Invoke(id, 1f);
#elif ENUM_EVENT
    public static void Face() => OnIncomingFaceTrackingOSCParameter?.Invoke(ExpressionId.JawOpen, 1f);
#else
    public static void Face() => OnIncomingFaceTrackingOSCParameter?.Invoke("JawOpen", 1f);
#endif
    public static void Animator() => OnIncomingAvatarFloatOSCParameter?.Invoke("JawOpen", 1f);
    public bool HandleIncoming(OscMessage packet) => true;
  }
}

namespace LucHeart.CoreOSC
{
  public class OscMessage
  {
    public string Address { get; set; }
    public object[] Arguments => new object[] { 1f };
  }
}

namespace MelonLoader
{
  public static class MelonLogger
  {
    public static bool Warned;
    public static void Warning(string message) { Warned = true; Console.WriteLine(message); }
    public static void Msg(string message) => Console.WriteLine(message);
  }
}

namespace Newtonsoft.Json
{
  public class JsonPropertyAttribute : Attribute
  {
    public JsonPropertyAttribute(string name) { }
  }
}

namespace HarmonyLib
{
  public static class AccessTools
  {
    public static MethodInfo Method(Type type, string name, Type[] args = null) =>
      type.GetMethod(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
  }
  public class HarmonyMethod
  {
    public HarmonyMethod(MethodInfo method) { }
  }
  public class Harmony
  {
    public Harmony(string id) { }
    public void Patch(MethodInfo method, HarmonyMethod prefix, HarmonyMethod postfix) { }
    public void UnpatchSelf() { }
  }
}
