
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using WindowsInput;
using WindowsInput.Native;

namespace ActivitySimulatorService
{
	public class Worker : BackgroundService
	{
		private readonly ILogger<Worker> _logger;
		private readonly InputSimulator _inputSimulator;
		private readonly Random _random;

		// Keep track of the last time we switched applications
		private DateTime _lastAppSwitch = DateTime.UtcNow;
		private readonly TimeSpan _appSwitchInterval = TimeSpan.FromMinutes(10);

		// A blocklist of console-type applications to ignore during app switching.
		private readonly List<string> _consoleAppBlacklist = new List<string>
		{
			"cmd", "powershell", "wt", "conhost", "WindowsTerminal"
		};

		#region P/Invoke for Window Management
		// These are native Windows functions that we need to call to manage windows.
		// We use P/Invoke (Platform Invocation Services) to call them from C#.

		/// <summary>
		/// A struct to hold X and Y coordinates.
		/// </summary>
		[StructLayout(LayoutKind.Sequential)]
		public struct POINT
		{
			public int X;
			public int Y;
		}

		/// <summary>
		/// Retrieves the cursor's position, in screen coordinates.
		/// </summary>
		[DllImport("user32.dll")]
		public static extern bool GetCursorPos(out POINT lpPoint);

		/// <summary>
		/// Brings the thread that created the specified window into the foreground and activates the window.
		/// </summary>
		[DllImport("user32.dll")]
		[return: MarshalAs(UnmanagedType.Bool)]
		private static extern bool SetForegroundWindow(IntPtr hWnd);

		/// <summary>
		/// Retrieves the handle to the foreground window (the window with which the user is currently working).
		/// </summary>
		[DllImport("user32.dll")]
		private static extern IntPtr GetForegroundWindow();

		/// <summary>
		/// Shows or hides a window. We use this to restore a minimized window.
		/// </summary>
		[DllImport("user32.dll")]
		private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

		/// <summary>
		/// Retrieves the specified system metric or system configuration setting.
		/// </summary>
		[DllImport("user32.dll")]
		private static extern int GetSystemMetrics(int nIndex);

		// Window state constants
		private const int SW_RESTORE = 9;

		// System Metrics constants for screen dimensions
		private const int SM_CXSCREEN = 0; // Screen width in pixels
		private const int SM_CYSCREEN = 1; // Screen height in pixels
		#endregion

		public Worker(ILogger<Worker> logger)
		{
			_logger = logger;
			_inputSimulator = new InputSimulator();
			_random = new Random();
		}

		/// <summary>
		/// This method is called when the service starts. It contains the main loop.
		/// </summary>
		protected override async Task ExecuteAsync(CancellationToken stoppingToken)
		{
			_logger.LogInformation("Activity Simulator Service running at: {time}", DateTimeOffset.Now);

			while (!stoppingToken.IsCancellationRequested)
			{
				try
				{
					// --- Simulate Short-Term Activity ---
					_logger.LogInformation("Simulating major activity at: {time}", DateTimeOffset.Now);
					await SimulateMajorActivity(stoppingToken);

					// --- Check if it's time to switch applications ---
					if (DateTime.UtcNow - _lastAppSwitch > _appSwitchInterval)
					{
						_logger.LogInformation("10-minute interval reached. Attempting to switch applications.");
						SwitchToRandomApplication();
						_lastAppSwitch = DateTime.UtcNow; // Reset the timer
					}

					// --- Wait for a random interval before next minor activity ---
					int delaySeconds = _random.Next(30, 90);
					_logger.LogInformation("Next activity simulation in {delaySeconds} seconds.", delaySeconds);
					await Task.Delay(TimeSpan.FromSeconds(delaySeconds), stoppingToken);
				}
				catch (OperationCanceledException)
				{
					break;
				}
				catch (Exception ex)
				{
					_logger.LogError(ex, "An unexpected error occurred in the activity simulator.");
					await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
				}
			}
		}

		/// <summary>
		/// Simulates more significant user activity by gliding the mouse across the screen and typing a sentence.
		/// </summary>
		private async Task SimulateMajorActivity(CancellationToken stoppingToken)
		{
			// 1. Smoothly move the mouse across the screen.
			GetCursorPos(out POINT startPoint);
			int screenWidth = GetSystemMetrics(SM_CXSCREEN);
			int screenHeight = GetSystemMetrics(SM_CYSCREEN);
			int endX = _random.Next(0, screenWidth);
			int endY = _random.Next(0, screenHeight);

			_logger.LogInformation("Moving mouse from ({startX}, {startY}) to ({endX}, {endY}).", startPoint.X, startPoint.Y, endX, endY);

			int steps = 100; // Number of steps for a smooth transition
			for (int i = 0; i <= steps; i++)
			{
				int currentX = startPoint.X + (int)((endX - startPoint.X) * (i / (double)steps));
				int currentY = startPoint.Y + (int)((endY - startPoint.Y) * (i / (double)steps));

				// The input simulator's mouse movement is based on a 0-65535 absolute coordinate system.
				_inputSimulator.Mouse.MoveMouseTo(currentX * 65535 / screenWidth, currentY * 65535 / screenHeight);
				await Task.Delay(5, stoppingToken); // Small delay for smooth animation
			}
			_logger.LogInformation("Mouse movement complete.");

			// 2. Simulate typing a sentence.
			string sentenceToType = "System check... activity nominal.";
			_inputSimulator.Keyboard.TextEntry(sentenceToType);
			_logger.LogInformation("Simulated typing a sentence.");
			await Task.Delay(500, stoppingToken);

			// 3. Simulate pressing backspace to delete the typed sentence.
			for (int i = 0; i < sentenceToType.Length; i++)
			{
				_inputSimulator.Keyboard.KeyPress(VirtualKeyCode.BACK);
				await Task.Delay(50, stoppingToken); // Human-like delay
			}
			_logger.LogInformation("Simulated deleting the typed sentence.");
		}

		/// <summary>
		/// Finds open user applications and switches the foreground focus to a random one,
		/// while avoiding console apps and the Visual Studio instance debugging this service.
		/// </summary>
		private void SwitchToRandomApplication()
		{
			try
			{
				// Get the name of this application's assembly to identify the debugging VS instance.
				string? currentAssemblyName = Assembly.GetExecutingAssembly().GetName().Name;

				// Get all processes and filter them based on the new rules.
				var processes = Process.GetProcesses()
					.Where(p =>
						// Rule 1: Must have a main window and title.
						p.MainWindowHandle != IntPtr.Zero &&
						!string.IsNullOrEmpty(p.MainWindowTitle) &&

						// Rule 2: Must not be in our console app blocklist.
						!_consoleAppBlacklist.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase) &&

						// Rule 3: If the process is Visual Studio, its title must not contain our project's name.
						// This prevents switching to the VS instance that is debugging this service.
						!(p.ProcessName.Equals("devenv", StringComparison.OrdinalIgnoreCase) &&
						  currentAssemblyName != null &&
						  p.MainWindowTitle.Contains(currentAssemblyName))
					).ToList();

				if (processes.Count > 1)
				{
					IntPtr currentForegroundWindow = GetForegroundWindow();
					var otherProcesses = processes
						.Where(p => p.MainWindowHandle != currentForegroundWindow)
						.ToList();

					if (otherProcesses.Any())
					{
						var targetProcess = otherProcesses[_random.Next(otherProcesses.Count)];
						_logger.LogInformation("Switching to application: {processName} ({title})", targetProcess.ProcessName, targetProcess.MainWindowTitle);
						IntPtr handle = targetProcess.MainWindowHandle;

						ShowWindow(handle, SW_RESTORE);
						SetForegroundWindow(handle);
					}
					else
					{
						_logger.LogInformation("Only one eligible application window found. Nothing to switch to.");
					}
				}
				else
				{
					_logger.LogInformation("Fewer than two eligible application windows are open. No switching needed.");
				}
			}
			catch (Exception ex)
			{
				_logger.LogError(ex, "Failed to switch application.");
			}
		}

		public override async Task StopAsync(CancellationToken stoppingToken)
		{
			_logger.LogInformation("Activity Simulator Service is stopping.");
			await base.StopAsync(stoppingToken);
		}
	}
}
