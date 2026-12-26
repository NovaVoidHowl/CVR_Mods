using ABI_RC.Systems.OSC.Modules;
using HarmonyLib;
using System.Reflection;
using System.Linq.Expressions;
using LucHeart.CoreOSC;
using uk.novavoidhowl.dev.cvrmods.DataFeed.Interfaces;
using uk.novavoidhowl.dev.cvrmods.DataFeed.Models;

namespace uk.novavoidhowl.dev.cvrmods.DataFeed.Services
{
  public class OSCParameterDataReader : IOSCParameterDataReader
  {
    private const string ParametersAddressPrefix = "/avatar/parameters/";
    private const string HarmonyId = "uk.novavoidhowl.dev.cvrmods.datafeed.oscparameters";
    private const int MinimumRecentMessageCapacity = 0;
    private const int MaximumRecentMessageCapacity = 2048;
    private const int MinimumArgumentStringLimit = 16;
    private const int MaximumArgumentStringLimit = 4096;

    private static readonly object ActiveReaderLock = new object();
    private static OSCParameterDataReader _activeReader;

    private readonly object _stateLock = new object();
    private readonly Dictionary<string, OSCParameterInfo> _parameters = new Dictionary<string, OSCParameterInfo>();
    private readonly List<OSCParameterMessageRecord> _recentMessages = new List<OSCParameterMessageRecord>();

    private HarmonyLib.Harmony _harmony;
    private bool _initialized;
    private Action _unsubscribeFace;
    private string _faceReason = "notInitialized";
    private string _faceSignature;
    private Delegate _faceHandler;
    private long _faceCount;
    private readonly Dictionary<int, string> _faceNames = new Dictionary<int, string>();
    private (string Name, int? Id, float Value, DateTime ObservedAt) _lastFaceUpdate;
    private int _avatarGeneration;

    public object NativeFaceTracking
    {
      get
      {
        lock (_stateLock)
        {
          var update = _lastFaceUpdate;
          var name = update.Name;
          if (update.Id.HasValue)
            _faceNames.TryGetValue(update.Id.Value, out name);
          return new
          {
            subscribed = _faceHandler != null, reason = _faceReason, signature = _faceSignature,
            callbackCount = _faceCount,
            lastUpdate = _faceCount == 0 ? null : new
            {
              name, id = update.Id, value = update.Value, observedAt = update.ObservedAt
            }
          };
        }
      }
    }
    private bool _stateChanged;
    private bool _dataFeedErrorOSCParameters;
    private int _recentMessageCapacity = 128;
    private bool _verboseArguments;
    private int _argumentStringLimit = 128;

    public IReadOnlyList<OSCParameterInfo> Parameters
    {
      get
      {
        lock (_stateLock)
        {
          return _parameters.Values.OrderBy(parameter => parameter.Name).ToList();
        }
      }
    }

    public IReadOnlyList<OSCParameterMessageInfo> RecentMessages
    {
      get
      {
        lock (_stateLock)
        {
          return _recentMessages.Select(BuildMessageInfo).ToList();
        }
      }
    }

    public int KnownParameterCount
    {
      get
      {
        lock (_stateLock)
        {
          return _parameters.Count;
        }
      }
    }

    public int RecentMessageCount
    {
      get
      {
        lock (_stateLock)
        {
          return _recentMessages.Count;
        }
      }
    }

    public bool DataFeedErrorOSCParameters
    {
      get
      {
        lock (_stateLock)
        {
          return _dataFeedErrorOSCParameters;
        }
      }
    }

    public void Initialize()
    {
      lock (_stateLock)
      {
        if (_initialized)
          return;

        OSCAvatarModule.OnIncomingAvatarFloatOSCParameter += OnIncomingAvatarFloatOSCParameter;
        OSCAvatarModule.OnIncomingAvatarIntOSCParameter += OnIncomingAvatarIntOSCParameter;
        OSCAvatarModule.OnIncomingAvatarBoolOSCParameter += OnIncomingAvatarBoolOSCParameter;
        OSCAvatarModule.OnIncomingAvatarNullOSCParameter += OnIncomingAvatarNullOSCParameter;

        lock (ActiveReaderLock)
        {
          _activeReader = this;
        }

        InstallHarmonyPatch();
        SubscribeFaceTracking();

        _initialized = true;
      }
    }

    public void Dispose()
    {
      lock (_stateLock)
      {
        if (!_initialized)
          return;

        OSCAvatarModule.OnIncomingAvatarFloatOSCParameter -= OnIncomingAvatarFloatOSCParameter;
        OSCAvatarModule.OnIncomingAvatarIntOSCParameter -= OnIncomingAvatarIntOSCParameter;
        OSCAvatarModule.OnIncomingAvatarBoolOSCParameter -= OnIncomingAvatarBoolOSCParameter;
        OSCAvatarModule.OnIncomingAvatarNullOSCParameter -= OnIncomingAvatarNullOSCParameter;

        if (_faceHandler != null)
        {
          try
          {
            _unsubscribeFace();
          }
          catch (Exception ex)
          {
            MelonLoader.MelonLogger.Warning($"OSC face tracking unsubscribe failed: {ex}");
          }
          _faceHandler = null;
          _unsubscribeFace = null;
        }
        _faceReason = "disposed";
        _harmony?.UnpatchSelf();
        _harmony = null;

        lock (ActiveReaderLock)
        {
          if (ReferenceEquals(_activeReader, this))
            _activeReader = null;
        }

        _initialized = false;
      }
    }

    public void Clear()
    {
      lock (_stateLock)
      {
        _avatarGeneration++;
        _faceNames.Clear();
        if (_parameters.Count == 0 && _recentMessages.Count == 0 && _faceCount == 0)
          return;

        _faceCount = 0;
        _lastFaceUpdate = default;
        _parameters.Clear();
        _recentMessages.Clear();
        _stateChanged = true;
      }
    }

    public void Configure(int recentMessageCapacity, bool verboseArguments, int argumentStringLimit)
    {
      var sanitizedCapacity = Clamp(
        recentMessageCapacity,
        MinimumRecentMessageCapacity,
        MaximumRecentMessageCapacity
      );
      var sanitizedStringLimit = Clamp(argumentStringLimit, MinimumArgumentStringLimit, MaximumArgumentStringLimit);

      lock (_stateLock)
      {
        var changed =
          _recentMessageCapacity != sanitizedCapacity
          || _verboseArguments != verboseArguments
          || _argumentStringLimit != sanitizedStringLimit;

        _recentMessageCapacity = sanitizedCapacity;
        _verboseArguments = verboseArguments;
        _argumentStringLimit = sanitizedStringLimit;
        TrimRecentMessages();

        _stateChanged |= changed;
      }
    }

    public bool UpdateOSCParameterState()
    {
      lock (_stateLock)
      {
        var stateChanged = _stateChanged;
        _stateChanged = false;
        return stateChanged;
      }
    }

    private void OnIncomingAvatarFloatOSCParameter(string parameterName, float value)
    {
      RecordAppliedParameter(parameterName, "float", value);
    }

    private void OnIncomingAvatarIntOSCParameter(string parameterName, int value)
    {
      RecordAppliedParameter(parameterName, "int", value);
    }

    private void OnIncomingAvatarBoolOSCParameter(string parameterName, bool value)
    {
      RecordAppliedParameter(parameterName, "bool", value);
    }

    private void OnIncomingAvatarNullOSCParameter(string parameterName)
    {
      RecordAppliedParameter(parameterName, "null", null);
    }

    private void SubscribeFaceTracking()
    {
      const string name = "OnIncomingFaceTrackingOSCParameter";
      const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
      var module = typeof(OSCAvatarModule);
      _faceSignature = null;
      try
      {
        // An event may have a private backing field. Always honor its accessors.
        var evt = module.GetEvent(name, flags);
        var field = evt == null ? module.GetField(name, flags) : null;
        var invoke = evt?.EventHandlerType.GetMethod("Invoke");
        var args = invoke?.GetParameters();
        _faceSignature = evt != null ? $"event {module.FullName}.{name}: {invoke}"
          : field != null ? $"field {module.FullName}.{name}: {field.FieldType}"
          : module.GetMember(name, flags).FirstOrDefault()?.ToString();
        if (field != null && field.IsStatic && !field.IsInitOnly && field.FieldType == typeof(Action<int, float>))
        {
          Action<int, float> callback = RecordFaceUpdate<int>;
          var add = Expression.Parameter(typeof(bool));
          var change = Expression.Lambda<Action<bool>>(
            Expression.Call(typeof(OSCParameterDataReader), nameof(ChangeFaceField), null,
              Expression.Field(null, field), Expression.Constant(callback), add), add).Compile();
          _unsubscribeFace = () => change(false);
          change(true);
          _faceHandler = callback;
        }
        else if (invoke != null && invoke.ReturnType == typeof(void) && args.Length == 2
          && (args[0].ParameterType == typeof(string) || args[0].ParameterType == typeof(int)
            || args[0].ParameterType.IsEnum)
          && args[1].ParameterType == typeof(float) && evt.GetAddMethod(true)?.IsStatic == true
          && evt.GetRemoveMethod(true)?.IsStatic == true)
        {
          var method = typeof(OSCParameterDataReader)
            .GetMethod(nameof(RecordFaceUpdate), BindingFlags.Instance | BindingFlags.NonPublic)
            .MakeGenericMethod(args[0].ParameterType);
          var handler = Delegate.CreateDelegate(evt.EventHandlerType, this, method);
          _unsubscribeFace = () => evt.GetRemoveMethod(true).Invoke(null, new object[] { handler });
          evt.GetAddMethod(true).Invoke(null, new object[] { handler });
          _faceHandler = handler;
        }
        else
        {
          _faceReason = _faceSignature == null ? "memberMissing" : "unsupportedMember";
          MelonLoader.MelonLogger.Warning($"Cannot observe {name}: {_faceReason} {_faceSignature}. Report CVR build.");
          return;
        }
        _faceReason = null;
        MelonLoader.MelonLogger.Msg($"Observing {_faceSignature}");
      }
      catch (Exception ex)
      {
        _faceReason = "subscriptionFailed";
        MelonLoader.MelonLogger.Warning($"Cannot observe {name}: {_faceSignature}. Report CVR build and error: {ex}");
      }
    }

    // Update the current invocation list atomically, including listeners added after ours.
    private static void ChangeFaceField(ref Action<int, float> field, Action<int, float> callback, bool add)
    {
      Action<int, float> before, after;
      do
      {
        before = System.Threading.Volatile.Read(ref field);
        after = add ? before + callback : before - callback;
      }
      while (!ReferenceEquals(System.Threading.Interlocked.CompareExchange(ref field, after, before), before));
    }

    private void RecordFaceUpdate<T>(T parameter, float value)
    {
      lock (_stateLock)
      {
        if (!_initialized || _faceHandler == null)
          return;

        // The callback carries no packet ID. Never attach it to a raw message.
        int? id = parameter is int number ? number : (int?)null;
        _lastFaceUpdate = (id.HasValue ? null : parameter?.ToString(), id, value, DateTime.UtcNow);
        _faceCount++;
        _stateChanged = true;
      }
    }

    private void InstallHarmonyPatch()
    {
      var original = AccessTools.Method(
        typeof(OSCAvatarModule),
        nameof(OSCAvatarModule.HandleIncoming),
        new[] { typeof(OscMessage) }
      );
      var prefix = AccessTools.Method(typeof(OSCParameterDataReader), nameof(HandleIncomingPrefix));
      var postfix = AccessTools.Method(typeof(OSCParameterDataReader), nameof(HandleIncomingPostfix));

      if (original == null || prefix == null || postfix == null)
      {
        _dataFeedErrorOSCParameters = true;
        _stateChanged = true;
        return;
      }

      _harmony = new HarmonyLib.Harmony(HarmonyId);
      _harmony.Patch(original, new HarmonyMethod(prefix), new HarmonyMethod(postfix));
    }

    private static void HandleIncomingPrefix(OscMessage packet, out OSCParameterMessageCapture __state)
    {
      __state = null;

      if (packet == null || string.IsNullOrEmpty(packet.Address))
        return;

      if (!packet.Address.StartsWith(ParametersAddressPrefix, StringComparison.OrdinalIgnoreCase))
        return;

      OSCParameterDataReader reader;
      lock (ActiveReaderLock)
        reader = _activeReader;
      if (reader == null)
        return;

      __state = new OSCParameterMessageCapture(
        System.Threading.Volatile.Read(ref reader._avatarGeneration),
        packet.Address,
        packet.Address.Substring(ParametersAddressPrefix.Length),
        packet.Arguments ?? new object[0],
        DateTime.UtcNow
      );
    }

    private static void HandleIncomingPostfix(bool __result, OSCParameterMessageCapture __state)
    {
      if (__state == null)
        return;

      OSCParameterDataReader reader;
      lock (ActiveReaderLock)
      {
        reader = _activeReader;
      }

      reader?.RecordRawMessage(__state, __result);
    }

    private void RecordRawMessage(OSCParameterMessageCapture capture, bool handledByCVR)
    {
      lock (_stateLock)
      {
        if (capture.Generation != _avatarGeneration)
          return;
        try
        {
          AddRecentMessage(
            new OSCParameterMessageRecord(
              capture.Address,
              capture.ParameterName,
              capture.Arguments,
              capture.ReceivedAt,
              handledByCVR,
              false,
              GetRawMessageReason(capture, handledByCVR)
            )
          );

          // The face callback can precede this postfix. Resolve names when reading the snapshot.
          if (handledByCVR && capture.Arguments.Count == 1 && capture.Arguments[0] is float)
          {
            var name = capture.Address.Substring(capture.Address.LastIndexOf('/') + 1);
            if (name.Length > 0)
            {
              var id = UnityEngine.Animator.StringToHash(name);
              _faceNames[id] = _faceNames.TryGetValue(id, out var prior) && prior != name ? null : name;
            }
          }
          _dataFeedErrorOSCParameters = false;
          _stateChanged = true;
        }
        catch (Exception)
        {
          _dataFeedErrorOSCParameters = true;
          _stateChanged = true;
        }
      }
    }

    private void RecordAppliedParameter(string parameterName, string valueType, object value)
    {
      if (string.IsNullOrEmpty(parameterName))
        return;

      lock (_stateLock)
      {
        try
        {
          var receivedCount = 1L;
          if (_parameters.TryGetValue(parameterName, out var existingParameter))
          {
            receivedCount = existingParameter.ReceivedCount + 1;
          }

          _parameters[parameterName] = new OSCParameterInfo(
            parameterName,
            ParametersAddressPrefix + parameterName,
            valueType,
            value,
            DateTime.UtcNow,
            receivedCount,
            true
          );

          MarkRecentMessageApplied(parameterName, valueType, value);

          _dataFeedErrorOSCParameters = false;
          _stateChanged = true;
        }
        catch (Exception)
        {
          _dataFeedErrorOSCParameters = true;
          _stateChanged = true;
        }
      }
    }

    private void AddRecentMessage(OSCParameterMessageRecord message)
    {
      if (_recentMessageCapacity == 0)
        return;

      _recentMessages.Add(message);
      TrimRecentMessages();
    }

    private void MarkRecentMessageApplied(string parameterName, string valueType, object value)
    {
      for (var i = _recentMessages.Count - 1; i >= 0; i--)
      {
        var message = _recentMessages[i];
        var age = DateTime.UtcNow - message.ReceivedAt;
        if (!message.HandledByCVR || message.AppliedToAvatar || age < TimeSpan.Zero || age > TimeSpan.FromSeconds(1))
          continue;

        if (!string.Equals(message.ParameterName, parameterName, StringComparison.Ordinal))
          continue;

        if (!MessageValueMatches(message, valueType, value))
          continue;

        _recentMessages[i] = message.WithApplied("Applied to current avatar");
        return;
      }
    }

    private bool MessageValueMatches(OSCParameterMessageRecord message, string valueType, object value)
    {
      if (message.Arguments.Count == 0)
        return valueType == "null";

      if (message.Arguments.Count != 1)
        return false;

      return ArgumentValueMatches(message.Arguments[0], valueType, value);
    }

    private bool ArgumentValueMatches(object argument, string valueType, object value)
    {
      switch (valueType)
      {
        case "bool":
          return argument is bool boolValue && value is bool appliedBool && boolValue == appliedBool;
        case "int":
          return argument is int intValue && value is int appliedInt && intValue == appliedInt;
        case "float":
          return argument is float floatValue && value is float appliedFloat && floatValue == appliedFloat;
        case "null":
          return argument == null && value == null;
        default:
          return false;
      }
    }

    private string GetRawMessageReason(OSCParameterMessageCapture capture, bool handledByCVR)
    {
      if (handledByCVR)
        return "Accepted by CVR avatar OSC handler; avatar application not confirmed";

      if (capture.Arguments.Count > 1)
        return "Unsupported argument count";

      if (capture.Arguments.Count == 1 && !IsSupportedAvatarParameterArgument(capture.Arguments[0]))
        return "Unsupported argument type";

      return "Rejected by CVR avatar OSC handler";
    }

    private static bool IsSupportedAvatarParameterArgument(object argument)
    {
      return argument is bool || argument is int || argument is float;
    }

    private OSCParameterMessageInfo BuildMessageInfo(OSCParameterMessageRecord message)
    {
      return new OSCParameterMessageInfo(
        message.Address,
        message.ParameterName,
        message.Arguments.Count,
        message.Arguments.Select(BuildArgumentInfo).ToList(),
        message.ReceivedAt,
        message.HandledByCVR,
        message.AppliedToAvatar,
        message.Reason
      );
    }

    private OSCParameterArgumentInfo BuildArgumentInfo(object argument)
    {
      return new OSCParameterArgumentInfo(GetValueType(argument), GetSerializableValue(argument));
    }

    private object GetSerializableValue(object value)
    {
      if (value == null)
        return null;

      if (value is string stringValue)
        return _verboseArguments ? stringValue : TruncateString(stringValue, _argumentStringLimit);

      if (value is bool || value is int || value is float || value is double || value is long)
        return value;

      return _verboseArguments
        ? value.ToString()
        : TruncateString(value.ToString(), _argumentStringLimit);
    }

    private static string GetValueType(object value)
    {
      if (value == null)
        return "null";

      if (value is bool)
        return "bool";

      if (value is int)
        return "int";

      if (value is float)
        return "float";

      if (value is string)
        return "string";

      return value.GetType().Name;
    }

    private static string TruncateString(string value, int maximumLength)
    {
      if (value == null || value.Length <= maximumLength)
        return value;

      return value.Substring(0, maximumLength) + "...";
    }

    private void TrimRecentMessages()
    {
      if (_recentMessages.Count <= _recentMessageCapacity)
        return;

      _recentMessages.RemoveRange(0, _recentMessages.Count - _recentMessageCapacity);
    }

    private static int Clamp(int value, int minimum, int maximum)
    {
      if (value < minimum)
        return minimum;

      return value > maximum ? maximum : value;
    }

    private class OSCParameterMessageCapture
    {
      public OSCParameterMessageCapture(
        int generation,
        string address,
        string parameterName,
        IReadOnlyList<object> arguments,
        DateTime receivedAt
      )
      {
        Generation = generation;
        Address = address;
        ParameterName = parameterName;
        Arguments = arguments.ToList();
        ReceivedAt = receivedAt;
      }

      public int Generation { get; }
      public string Address { get; }
      public string ParameterName { get; }
      public IReadOnlyList<object> Arguments { get; }
      public DateTime ReceivedAt { get; }
    }

    private class OSCParameterMessageRecord
    {
      public OSCParameterMessageRecord(
        string address,
        string parameterName,
        IReadOnlyList<object> arguments,
        DateTime receivedAt,
        bool handledByCVR,
        bool appliedToAvatar,
        string reason
      )
      {
        Address = address;
        ParameterName = parameterName;
        Arguments = arguments.ToList();
        ReceivedAt = receivedAt;
        HandledByCVR = handledByCVR;
        AppliedToAvatar = appliedToAvatar;
        Reason = reason;
      }

      public string Address { get; }
      public string ParameterName { get; }
      public IReadOnlyList<object> Arguments { get; }
      public DateTime ReceivedAt { get; }
      public bool HandledByCVR { get; }
      public bool AppliedToAvatar { get; }
      public string Reason { get; }

      public OSCParameterMessageRecord WithApplied(string reason)
      {
        return new OSCParameterMessageRecord(
          Address,
          ParameterName,
          Arguments,
          ReceivedAt,
          HandledByCVR,
          true,
          reason
        );
      }
    }
  }
}
