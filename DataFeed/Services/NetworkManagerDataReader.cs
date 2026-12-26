using ABI_RC.Core.Networking.Garrison;
using GameCommon.Client;
using HarmonyLib;
using System.Reflection;
using uk.novavoidhowl.dev.cvrmods.DataFeed.Interfaces;

namespace uk.novavoidhowl.dev.cvrmods.DataFeed.Services
{
  public class NetworkManagerDataReader : INetworkManagerDataReader
  {
    // The public Garrison API exposes a boolean, so read the client state to keep reporting "Connecting".
    private static readonly FieldInfo ClientField = AccessTools.Field(typeof(GarrisonConnection), "_client");

    private int _gameNetworkPing;
    private bool _isConnected;
    private string _connectionState;
    private bool _dataFeedErrorNetworkManager;

    public int GameNetworkPing => _gameNetworkPing;
    public bool IsConnected => _isConnected;
    public string ConnectionState => _connectionState;
    public bool DataFeedErrorNetworkManager => _dataFeedErrorNetworkManager;

    public bool UpdateNetworkManagerState()
    {
      var connection = GarrisonConnection.Instance;
      var connectionState = "Unknown";
      var isConnected = false;
      var ping = 0;
      var hasError = connection == null;

      if (connection != null)
      {
        try
        {
          isConnected = connection.IsConnected();
          connectionState = isConnected ? "Connected" : GetDisconnectedState(connection);
          if (isConnected)
          {
            var roundTripTime = connection.Ping.GetValueOrDefault();
            ping = (int)Math.Min(roundTripTime, int.MaxValue);
          }
        }
        catch (System.Exception)
        {
          hasError = true;
          isConnected = false;
          connectionState = "Error";
        }
      }

      var stateChanged =
        _dataFeedErrorNetworkManager != hasError
        || _isConnected != isConnected
        || _connectionState != connectionState
        || _gameNetworkPing != ping;

      _dataFeedErrorNetworkManager = hasError;
      _isConnected = isConnected;
      _connectionState = connectionState;
      _gameNetworkPing = ping;

      return stateChanged;
    }

    private static string GetDisconnectedState(GarrisonConnection connection)
    {
      var client = ClientField?.GetValue(connection) as GarrisonClient;
      return client?.State switch
      {
        ClientState.Connecting or ClientState.Authenticating or ClientState.Waiting => "Connecting",
        _ => "Disconnected",
      };
    }
  }
}
