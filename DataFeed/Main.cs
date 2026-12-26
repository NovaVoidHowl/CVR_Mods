using UnityEngine;
using System.Collections;
using MelonLoader;
using ABI_RC.Core.Savior;
using ABI_RC.Core.Player;
using ABI_RC.Systems.GameEventSystem;
using ABI.CCK.Components;
using ABI_RC.Systems.Movement;
using uk.novavoidhowl.dev.cvrmods.DataFeed.api;
using uk.novavoidhowl.dev.cvrmods.DataFeed.helpers;
using uk.novavoidhowl.dev.cvrmods.DataFeed.Services;
using uk.novavoidhowl.dev.cvrmods.DataFeed.Interfaces;
using uk.novavoidhowl.dev.cvrmods.DataFeed.Models;
using uk.novavoidhowl.dev.cvrmods.DataFeed.abi_api_connectors;

namespace uk.novavoidhowl.dev.cvrmods.DataFeed
{
  public class DataFeed : MelonMod
  {
    public event EventHandler StateChanged;
    public event EventHandler AvatarChanged;
    public event EventHandler InstanceChanged;

    // Melon Loader vars should stay public
#pragma warning disable S1104
    // Core Mellon Loader Vars
    public MelonPreferences_Entry<bool> meEnable;
    public MelonPreferences_Entry<bool> meAvatarParamSetEnabled;

    public MelonPreferences_Entry<bool> meAPIEnable;
    public MelonPreferences_Entry<string> meRestAPIPort;
    public MelonPreferences_Entry<string> meWebsocketAPIPort;
    public MelonPreferences_Entry<string> meAPIKey;
    public MelonPreferences_Entry<int> meOSCParameterRecentMessageCapacity;
    public MelonPreferences_Entry<bool> meOSCParameterVerboseArguments;
    public MelonPreferences_Entry<int> meOSCParameterArgumentStringLimit;
#pragma warning restore S1104

    // Data Feed Vars
    private bool dataFeedDisabled;
    public bool DataFeedDisabled => dataFeedDisabled;

    #region Avatar Data
    private string currentAvatarId;
    private int _avatarLoadGeneration;
    public string CurrentAvatarId => currentAvatarId;
    private AvatarAbiApiInfo currentAvatarDetails;
    public AvatarAbiApiInfo CurrentAvatarDetails => currentAvatarDetails;
    #endregion

    #region World Data
    private string currentWorldId;
    public string CurrentWorldId => currentWorldId;
    private WorldAbiApiInfo currentWorldDetails;
    public WorldAbiApiInfo CurrentWorldDetails => currentWorldDetails;
    #endregion

    // API Server
    private ApiConfig apiConfig;
    private ApiServer apiServer;

    public ApiConfig ApiConfig => apiConfig;

    private readonly object _stateLock = new object();

    private readonly IMetaPortDataReader _metaPortReader;
    private readonly IAvatarParameterManager _avatarParameterManager;
    private readonly IBetterBetterCharacterControllerDataReader _bbccReader;
    private readonly INetworkManagerDataReader _networkManagerReader;
    private readonly ICommsDataReader _commsReader;
    private readonly IFPSDataReader _fpsReader;
    private readonly IOSCDataReader _oscReader;
    private readonly IOSCParameterDataReader _oscParameterReader;

    // Network update throttling (similar to game menu)
    private float _timeLastNetworkUpdate = 0f;

    public DataFeed()
    {
      _metaPortReader = new MetaPortDataReader();
      _avatarParameterManager = new AvatarParameterManager();
      _bbccReader = new BetterBetterCharacterControllerDataReader();
      _networkManagerReader = new NetworkManagerDataReader();
      _commsReader = new CommsDataReader();
      _fpsReader = new FPSDataReader();
      _oscReader = new OSCDataReader();
      _oscParameterReader = new OSCParameterDataReader();
    }

    // Expose the interface readers
    public IMetaPortDataReader MetaPortReader => _metaPortReader;
    public IBetterBetterCharacterControllerDataReader BBCCReader => _bbccReader;
    public INetworkManagerDataReader NetworkManagerReader => _networkManagerReader;
    public ICommsDataReader CommsReader => _commsReader;
    public IFPSDataReader FPSReader => _fpsReader;
    public IOSCDataReader OSCReader => _oscReader;
    public IOSCParameterDataReader OSCParameterReader => _oscParameterReader;

    // On Melon Load
    public override void OnInitializeMelon()
    {
      // Melon Config
      var _MelonCategoryDataFeed = MelonPreferences.CreateCategory(nameof(DataFeed));
      meEnable = _MelonCategoryDataFeed.CreateEntry(
        "Enable",
        true,
        description: "Enables or Disables the data feed, note values will default to true when disabled ."
      );
      meAvatarParamSetEnabled = _MelonCategoryDataFeed.CreateEntry(
        "Avatar Parameter Output Enabled",
        true,
        description: "Enables or Disables setting of Avatar Parameters."
      );

      meAPIEnable = _MelonCategoryDataFeed.CreateEntry(
        "API Enable",
        true,
        description: "Enables or Disables the API server"
      );

      meRestAPIPort = _MelonCategoryDataFeed.CreateEntry(
        "REST API Port",
        "8080",
        description: "Port for the API server"
      );
      meWebsocketAPIPort = _MelonCategoryDataFeed.CreateEntry(
        "Websocket API Port",
        "8081",
        description: "Port for the Websocket API server"
      );

      meAPIKey = _MelonCategoryDataFeed.CreateEntry(
        "API Key",
        _MelonCategoryDataFeed.GetEntry<string>("API_Key")?.Value ?? Guid.NewGuid().ToString(),
        description: "API Key to access the local DataFeed server",
        is_hidden: true // hide the key from the UI to prevent accidental leaks
      );
      meOSCParameterRecentMessageCapacity = _MelonCategoryDataFeed.CreateEntry(
        "OSC Parameter Recent Message Capacity",
        128,
        description: "Maximum number of recent OSC avatar parameter messages retained for diagnostics."
      );
      meOSCParameterVerboseArguments = _MelonCategoryDataFeed.CreateEntry(
        "OSC Parameter Verbose Arguments",
        false,
        description: "Include full OSC argument values in recent OSC avatar parameter diagnostics."
      );
      meOSCParameterArgumentStringLimit = _MelonCategoryDataFeed.CreateEntry(
        "OSC Parameter Argument String Limit",
        128,
        description: "Maximum string length for OSC avatar parameter diagnostic arguments when verbose output is disabled."
      );

      // Force save preferences to file so users don't need to change a setting first
      MelonPreferences.Save();

      // Event Listeners MelonLoader
      meEnable.OnEntryValueChanged.Subscribe(
        (oldValue, newValue) =>
        {
          OnMeEnableChanged(oldValue, newValue);
        }
      );
      meAvatarParamSetEnabled.OnEntryValueChanged.Subscribe(
        (oldValue, newValue) =>
        {
          OnMeAvatarParamSetEnabledChanged(oldValue, newValue);
        }
      );

      meAPIEnable.OnEntryValueChanged.Subscribe(
        (oldValue, newValue) =>
        {
          OnMeAPIEnableChanged(oldValue, newValue);
        }
      );

      meRestAPIPort.OnEntryValueChanged.Subscribe(
        (oldValue, newValue) =>
        {
          OnMeAPIPortChanged(oldValue, newValue);
        }
      );

      meWebsocketAPIPort.OnEntryValueChanged.Subscribe(
        (oldValue, newValue) =>
        {
          OnMeWebsocketAPIPortChanged(oldValue, newValue);
        }
      );
      meOSCParameterRecentMessageCapacity.OnEntryValueChanged.Subscribe(
        (oldValue, newValue) =>
        {
          OnMeOSCParameterPreferenceChanged();
        }
      );
      meOSCParameterVerboseArguments.OnEntryValueChanged.Subscribe(
        (oldValue, newValue) =>
        {
          OnMeOSCParameterPreferenceChanged();
        }
      );
      meOSCParameterArgumentStringLimit.OnEntryValueChanged.Subscribe(
        (oldValue, newValue) =>
        {
          OnMeOSCParameterPreferenceChanged();
        }
      );

      ConfigureOSCParameterReader();
      _oscParameterReader.Initialize();

      // Event Listeners CVR,
      // Note: more of these these can be found in the CVRGameEventSystem class under the
      // ABI_RC.Systems.GameEventSystem namespace if needed

      CVRGameEventSystem.Initialization.OnPlayerSetupStart.AddListener(() =>
      {
        GeneralHelper.DebugLog("Player Setup Start");
        UpdateDataFeed();
      });

      CVRGameEventSystem.Instance.OnConnected.AddListener(OnInstanceConnected);
      CVRGameEventSystem.Avatar.OnLocalAvatarLoad.AddListener(OnAvatarLoaded);

      #region api init
      apiConfig = new ApiConfig
      {
        WebSocketPort = meWebsocketAPIPort.Value,
        RestApiPort = meRestAPIPort.Value,
        ApiKey = meAPIKey.Value
      };
      GeneralHelper.DebugLog($"Initialized API config with key: {apiConfig.ApiKey}");
      if (meAPIEnable.Value)
      {
        apiServer = new ApiServer(this, apiConfig);
        apiServer.Start();
      }
      #endregion // api init

      // Note: Ping updates are now handled by NetworkManagerReader in the main update loop
    }

    // Update network status continuously (similar to how the game menu does it)
    public override void OnUpdate()
    {
      // Only update network status, not the full data feed (to avoid performance issues)
      if (meEnable.Value && Time.time - _timeLastNetworkUpdate > 0.5f) // Update every 0.5 seconds
      {
        _networkManagerReader.UpdateNetworkManagerState();
        _commsReader.UpdateCommsState();
        _fpsReader.UpdateFPS();
        if (_oscReader.UpdateOSCState())
        {
          OnStateChanged();
          SetAvatarParameters();
        }
        ConfigureOSCParameterReader();
        if (_oscParameterReader.UpdateOSCParameterState())
        {
          OnStateChanged();
        }
        _timeLastNetworkUpdate = Time.time;
      }
    }

    private void OnMeEnableChanged(bool oldValue, bool newValue)
    {
      if (oldValue == newValue)
      {
        // no change in value
        GeneralHelper.DebugLog("Data Feed Enable parameter event triggered, but has not changed.");
      }
      else
      {
        MelonLogger.Msg("Data Feed Enabled: " + newValue);
        UpdateDataFeed();
        SetAvatarParameters();

        if (!newValue && apiServer != null)
        {
          GeneralHelper.DebugLog("Disabling API Server due to Data Feed being disabled.");
          apiServer.Stop();
          apiServer = null;
        }
        else if (newValue && meAPIEnable.Value && apiServer == null)
        {
          GeneralHelper.DebugLog("Enabling API Server due to Data Feed being enabled.");
          apiServer = new ApiServer(this, apiConfig);
          apiServer.Start();
        }
      }
    }

    private void OnMeAvatarParamSetEnabledChanged(bool oldValue, bool newValue)
    {
      if (oldValue == newValue)
      {
        // no change in value
        GeneralHelper.DebugLog("Avatar Parameter Output Enabled parameter event triggered, but has not changed.");
      }
      else
      {
        MelonLogger.Msg("Avatar Parameter Output Enabled: " + newValue);
        UpdateDataFeed();
        SetAvatarParameters();
      }
    }

    private void OnMeAPIEnableChanged(bool oldValue, bool newValue)
    {
      if (oldValue == newValue)
        return;

      if (newValue && meEnable.Value)
      {
        MelonLogger.Msg("API Server Enabled");
        apiServer = new ApiServer(this, apiConfig);
        apiServer.Start();
      }
      else
      {
        MelonLogger.Msg("API Server Disabled");
        apiServer?.Stop();
        apiServer = null;
      }

      // Update the avatar parameters
      SetAvatarParameters();
    }

    // Update existing OnMeAPIPortChanged method
    private void OnMeAPIPortChanged(string oldValue, string newValue)
    {
      if (oldValue == newValue)
        return;

      GeneralHelper.DebugLog($"REST API Port changed from {oldValue} to {newValue}");
      apiConfig.RestApiPort = newValue;

      if (meAPIEnable.Value && apiServer != null)
      {
        apiServer.Stop();
        apiServer = new ApiServer(this, apiConfig);
        apiServer.Start();
      }
    }

    private void OnMeWebsocketAPIPortChanged(string oldValue, string newValue)
    {
      if (oldValue == newValue)
        return;

      GeneralHelper.DebugLog($"WebSocket API Port changed from {oldValue} to {newValue}");
      apiConfig.WebSocketPort = newValue;

      if (meAPIEnable.Value && apiServer != null)
      {
        apiServer.Stop();
        apiServer = new ApiServer(this, apiConfig);
        apiServer.Start();
      }
    }

    private void OnMeOSCParameterPreferenceChanged()
    {
      ConfigureOSCParameterReader();
      OnStateChanged();
    }

    private void ConfigureOSCParameterReader()
    {
      _oscParameterReader.Configure(
        meOSCParameterRecentMessageCapacity.Value,
        meOSCParameterVerboseArguments.Value,
        meOSCParameterArgumentStringLimit.Value
      );
    }

    private async void OnInstanceConnected(string message)
    {
      // Update MetaPort data immediately to get current world information
      _metaPortReader.UpdateInstanceInfo();

      string worldId = _metaPortReader.CurrentWorldId;
      WorldAbiApiInfo worldDetails = null;

      // Fetch world details from ABI API outside of lock
      try
      {
        if (!string.IsNullOrEmpty(worldId))
        {
          worldDetails = await WorldAbiApiService.RequestWorldDetails(worldId);
        }
      }
      catch (Exception ex)
      {
        MelonLogger.Error($"Failed to fetch world details for {worldId}: {ex.Message}");
      }

      lock (_stateLock)
      {
        currentWorldId = worldId;
        currentWorldDetails = worldDetails;

        UpdateDataFeed();
        PrintCurrentDataFeedValues();
        SetAvatarParameters();
        OnStateChanged();
        OnInstanceChanged();
      }
    }

    private async void OnAvatarLoaded(CVRAvatar avatar)
    {
      int generation;
      lock (_stateLock)
      {
        generation = ++_avatarLoadGeneration;
        _oscParameterReader.Clear();
        currentAvatarId = null;
        currentAvatarDetails = null;
      }
      if (avatar?.gameObject == null)
        return;

      GameObject currentAvatarGameObject = avatar.gameObject;
      // get the CVRAssetInfo component on the avatar
      CVRAssetInfo assetInfo = currentAvatarGameObject.GetComponent<CVRAssetInfo>();
      if (assetInfo == null) // should not be possible, but just in case
      {
        MelonLogger.Warning("CVRAvatarAssetInfo component not found on avatar.");
        return;
      }

      string avatarId = assetInfo.objectId;
      currentAvatarId = avatarId;
      AvatarAbiApiInfo avatarDetails = null;

      // Fetch avatar details from ABI API outside of lock
      try
      {
        avatarDetails = await AvatarAbiApiService.RequestAvatarDetails(avatarId);
      }
      catch (Exception ex)
      {
        MelonLogger.Error($"Failed to fetch avatar details for {avatarId}: {ex.Message}");
      }

      lock (_stateLock)
      {
        if (generation != _avatarLoadGeneration)
          return;
        currentAvatarDetails = avatarDetails;

        UpdateDataFeed();
        PrintCurrentDataFeedValues();
        SetAvatarParameters();
        OnAvatarChanged();
      }
    }

    private void UpdateDataFeed()
    {
      // Update dataFeedDisabled based on meEnable value
      dataFeedDisabled = !meEnable.Value;

      if (!meEnable.Value)
      {
        return;
      }

      var stateChanged = false;
      stateChanged |= _bbccReader.UpdateBBCCState();
      stateChanged |= _metaPortReader.UpdateMetaPortState();
      stateChanged |= _networkManagerReader.UpdateNetworkManagerState();
      stateChanged |= _oscReader.UpdateOSCState();
      stateChanged |= _oscParameterReader.UpdateOSCParameterState();

      if (stateChanged)
      {
        OnStateChanged();
      }
    }

    private void SetAvatarParameters()
    {
      var worldRules = new WorldRuleParameters(
        meAvatarParamSetEnabled.Value,
        BBCCReader.FlyingAllowed,
        MetaPortReader.PropsAllowed,
        MetaPortReader.PortalsAllowed,
        MetaPortReader.NameplatesEnabled
      );

      var modStatus = new ModStatusParameters(meEnable.Value, DataFeedDisabled, !meAPIEnable.Value);

      var platformState = new PlatformStateParameters(
        BBCCReader.DataFeedErrorBBCC,
        MetaPortReader.DataFeedErrorMetaPort,
        OSCReader.DataFeedErrorOSC,
        OSCReader.OSCEnabled,
        OSCReader.OSCRunning
      );

      _avatarParameterManager.SetParameters(worldRules, modStatus, platformState);
    }

    private void PrintCurrentDataFeedValues()
    {
      // Log the values to the melon logger
      MelonLogger.Msg("Data Feed:");
      MelonLogger.Msg("FlyingAllowed: " + BBCCReader.FlyingAllowed);
      MelonLogger.Msg("PropsAllowed: " + MetaPortReader.PropsAllowed);
      MelonLogger.Msg("PortalsAllowed: " + MetaPortReader.PortalsAllowed);
      MelonLogger.Msg("NameplatesEnabled: " + MetaPortReader.NameplatesEnabled);
      MelonLogger.Msg("Current World ID: " + currentWorldId);
      MelonLogger.Msg("World Details Available: " + (currentWorldDetails != null));
      MelonLogger.Msg("Data Feed Status:");
      MelonLogger.Msg("BBCC Error: " + BBCCReader.DataFeedErrorBBCC);
      MelonLogger.Msg("MetaPort Error: " + MetaPortReader.DataFeedErrorMetaPort);
      MelonLogger.Msg("OSC Enabled: " + OSCReader.OSCEnabled);
      MelonLogger.Msg("OSC Running: " + OSCReader.OSCRunning);
      MelonLogger.Msg("OSC Error: " + OSCReader.DataFeedErrorOSC);
      MelonLogger.Msg("Data Feed Disabled: " + DataFeedDisabled);
    }

    public override void OnApplicationQuit()
    {
      // any on quit code here, ie closing connections etc

      apiServer?.Stop();
      _oscParameterReader.Dispose();
    }

    protected virtual void OnStateChanged()
    {
      StateChanged?.Invoke(this, EventArgs.Empty);
    }

    protected virtual void OnAvatarChanged()
    {
      AvatarChanged?.Invoke(this, EventArgs.Empty);
    }

    protected virtual void OnInstanceChanged()
    {
      InstanceChanged?.Invoke(this, EventArgs.Empty);
    }

    // Add new methods to get instance and avatar data for API
    public object GetCurrentInstanceData()
    {
      return new
      {
        currentInstanceId = MetaPortReader.CurrentInstanceId,
        currentInstanceName = MetaPortReader.CurrentInstanceName,
        currentWorldId = MetaPortReader.CurrentWorldId,
        currentInstancePrivacy = MetaPortReader.CurrentInstancePrivacy,
        worldDetails = CurrentWorldDetails ?? new WorldAbiApiInfo(),
        detailsAvailable = CurrentWorldDetails != null
      };
    }

    public object GetCurrentAvatarData()
    {
      return new
      {
        currentAvatarId = CurrentAvatarId,
        avatarDetails = CurrentAvatarDetails ?? new AvatarAbiApiInfo(),
        detailsAvailable = CurrentAvatarDetails != null
      };
    }

    public object GetCurrentOSCData()
    {
      _oscReader.UpdateOSCState();

      return new
      {
        oscEnabled = OSCReader.OSCEnabled,
        oscRunning = OSCReader.OSCRunning,
        oscVerboseLogging = OSCReader.OSCVerboseLogging,
        inboundAddress = OSCReader.InboundAddress,
        inboundPort = OSCReader.InboundPort,
        outboundAddress = OSCReader.OutboundAddress,
        outboundPort = OSCReader.OutboundPort,
        oscQueryServiceName = OSCReader.OSCQueryServiceName,
        connectedOscClients = OSCReader.ConnectedOSCClients,
        oscClients = OSCReader.OSCClients,
        dataFeedErrorOSC = OSCReader.DataFeedErrorOSC
      };
    }

    public object GetCurrentOSCParameterData()
    {
      _oscReader.UpdateOSCState();
      ConfigureOSCParameterReader();

      return new
      {
        oscEnabled = OSCReader.OSCEnabled,
        oscRunning = OSCReader.OSCRunning,
        currentAvatarId = CurrentAvatarId,
        knownParameterCount = OSCParameterReader.KnownParameterCount,
        nativeFaceTracking = OSCParameterReader.NativeFaceTracking,
        recentMessageCount = OSCParameterReader.RecentMessageCount,
        parameters = OSCParameterReader.Parameters,
        recentMessages = OSCParameterReader.RecentMessages,
        dataFeedErrorOSCParameters = OSCParameterReader.DataFeedErrorOSCParameters
      };
    }
  }
}
