using System;
using System.Threading;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace Rebind.Services
{
    public class ViGEmService : IDisposable
    {
        private ViGEmClient? _client;
        private IXbox360Controller? _controller;

        public bool IsConnected { get; private set; }
        public string? ErrorMessage { get; private set; }

        public ViGEmService()
        {
            try
            {
                _client = new ViGEmClient();
                _controller = _client.CreateXbox360Controller();
                _controller.Connect();
                // X and Y belong to the same sample. Submit only after both are set.
                _controller.AutoSubmitReport = false;
                IsConnected = true;
            }
            catch (Exception ex)
            {
                IsConnected = false;
                ErrorMessage = ex.Message;
                Console.WriteLine($"VIGEM ERROR: {ex.Message}");
            }
        }

        public void SetButton(Xbox360Button button, bool pressed)
        {
            try
            {
                _controller?.SetButtonState(button, pressed);
                _controller?.SubmitReport();
            }
            catch { }
        }

        public void SetLeftStick(short x, short y)
        {
            try
            {
                _controller?.SetAxisValue(Xbox360Axis.LeftThumbX, x);
                _controller?.SetAxisValue(Xbox360Axis.LeftThumbY, y);
                _controller?.SubmitReport();
            }
            catch { }
        }

        public void Dispose()
        {
            try { _controller?.Disconnect(); } catch { }
            try { _client?.Dispose(); } catch { }
        }
    }
}
