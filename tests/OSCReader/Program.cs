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
reader.Initialize();
reader.Initialize();
dynamic Face() => reader.NativeFaceTracking;
var prefix = HarmonyLib.AccessTools.Method(typeof(OSCParameterDataReader), "HandleIncomingPrefix");
var postfix = HarmonyLib.AccessTools.Method(typeof(OSCParameterDataReader), "HandleIncomingPostfix");
object Capture()
{
  object[] values = { new OscMessage(), null };
  prefix.Invoke(null, values);
  return values[1];
}

postfix.Invoke(null, new[] { (object)true, Capture() });
Check(Face().callbackCount == 0 && reader.KnownParameterCount == 0, "acceptance alone");
reader.UpdateOSCParameterState();
OSCAvatarModule.Face();
#if UNSUPPORTED
Check(!Face().subscribed && Face().callbackCount == 0 && MelonLoader.MelonLogger.Warned, "unsupported");
#else
Check(Face().subscribed && Face().callbackCount == 1 && reader.UpdateOSCParameterState(), "one callback");
Check(Face().lastUpdate.name == "JawOpen" && Face().lastUpdate.value == 1f, "payload");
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
Check(!OSCAvatarModule.Listening, "unsubscribed");
Console.WriteLine("OSC reader checks passed");

namespace ABI_RC.Systems.OSC.Modules
{
  public class OSCAvatarModule
  {
    public static event Action<string, float> OnIncomingAvatarFloatOSCParameter;
    public static event Action<string, int> OnIncomingAvatarIntOSCParameter;
    public static event Action<string, bool> OnIncomingAvatarBoolOSCParameter;
    public static event Action<string> OnIncomingAvatarNullOSCParameter;
#if UNSUPPORTED
    public static event Action<string, double> OnIncomingFaceTrackingOSCParameter;
#else
    public static event Action<string, float> OnIncomingFaceTrackingOSCParameter;
#endif
    public static bool Listening => OnIncomingFaceTrackingOSCParameter != null;
    public static void Face() => OnIncomingFaceTrackingOSCParameter?.Invoke("JawOpen", 1f);
    public static void Animator() => OnIncomingAvatarFloatOSCParameter?.Invoke("JawOpen", 1f);
    public bool HandleIncoming(OscMessage packet) => true;
  }
}

namespace LucHeart.CoreOSC
{
  public class OscMessage
  {
    public string Address => "/avatar/parameters/JawOpen";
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
