using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MasterApp
{
    class Master
    {
        private const string PipeName = "NumberGuessingPipe";
        private static int _targetNumber;
        private static DateTime _startTime;
        private static bool _gameOver = false;
        private static readonly object _lockObj = new object();

        // FIX: Made static so ProcessMessage can signal the pipe servers to stop immediately
        private static readonly CancellationTokenSource _cts = new CancellationTokenSource();

        static async Task Main(string[] args)
        {
            // Parse arguments: default to 2 agents if not specified
            int numberOfAgents = 2;
            if (args.Length > 0 && int.TryParse(args[0], out int parsedAgents))
            {
                if (parsedAgents > 0) numberOfAgents = parsedAgents;
            }

            // 1. Generate random target number
            Random rand = new Random();
            _targetNumber = rand.Next(1, 1001);
            Console.WriteLine($"[Master] Target number generated: {_targetNumber}");
            Console.WriteLine($"[Master] Starting {numberOfAgents} agents...");

            _startTime = DateTime.Now;

            // 2. Start Named Pipe Server instances to handle connections
            Task[] serverTasks = new Task[numberOfAgents];
            for (int i = 0; i < numberOfAgents; i++)
            {
                serverTasks[i] = StartPipeServerAsync(_cts.Token);
            }

            // 3. Launch Agent processes
            for (int i = 1; i <= numberOfAgents; i++)
            {
                string agentName = numberOfAgents == 2 ? (i == 1 ? "First" : "Second") : i.ToString();
                LaunchAgent(agentName, i - 1);
            }

            // Wait until the winning message triggers cancellation
            try
            {
                await Task.WhenAll(serverTasks);
            }
            catch (Exception)
            {
                // Catches the collective cancellation gracefully
            }

            Console.WriteLine("\n[Master] Game session finished. All pipe servers shut down.");
            Console.WriteLine("Press any key to exit Master...");
            Console.ReadKey();
        }

        static void LaunchAgent(string name, int coreIndex)
        {
            ProcessStartInfo startInfo = new ProcessStartInfo
            {
                FileName = "Agent.exe", // Ensure Agent.exe is compiled to the same directory
                Arguments = $"{name} {_targetNumber}",
                UseShellExecute = false,
                CreateNoWindow = false // Set to false to pop out individual agent visual loops
            };

            try
            {
                Process process = Process.Start(startInfo);

                // Assign Agent to a specific physical CPU core using affinity bitmask
                if (process != null && !process.HasExited)
                {
                    // Core 0 = 1, Core 1 = 2, Core 2 = 4, Core 3 = 8, etc.
                    int mask = 1 << (coreIndex % Environment.ProcessorCount);
                    process.ProcessorAffinity = (IntPtr)mask;
                    Console.WriteLine($"[Master] Assigned Agent {name} to CPU Core {coreIndex % Environment.ProcessorCount}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Master] Could not configure Agent {name}: {ex.Message}");
            }
        }

        static async Task StartPipeServerAsync(CancellationToken token)
        {
            using (var server = new NamedPipeServerStream(PipeName, PipeDirection.In,
                NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Message, PipeOptions.Asynchronous))
            {
                try
                {
                    // Will abort instantly if token is cancelled
                    await server.WaitForConnectionAsync(token);

                    using (var reader = new StreamReader(server, Encoding.UTF8))
                    {
                        while (!token.IsCancellationRequested && server.IsConnected)
                        {
                            string message = await reader.ReadLineAsync();
                            if (message != null)
                            {
                                ProcessMessage(message);
                                break;
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // Expected termination when another agent wins
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Master Error]: {ex.Message}");
                }
            }
        }

        static void ProcessMessage(string message)
        {
            lock (_lockObj)
            {
                TimeSpan elapsed = DateTime.Now - _startTime;

                // First correct message wins
                if (!_gameOver)
                {
                    _gameOver = true;
                    Console.WriteLine("\n==========================================");
                    Console.WriteLine(message); // Prints: "Agent <name> guessed the number X."
                    Console.WriteLine($"Winner: Agent {message.Split(' ')[1]}");
                    Console.WriteLine($"Time taken: {elapsed.TotalMilliseconds:F2} ms");
                    Console.WriteLine("==========================================");

                    // FIX: Break out of the blocking Task.WhenAll in Main immediately
                    _cts.Cancel();
                }
                else
                {
                    Console.WriteLine($"[Late Arrival] {message} (Finished in {elapsed.TotalMilliseconds:F2} ms)");
                }
            }
        }
    }
}