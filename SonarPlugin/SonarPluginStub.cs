using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DryIoc;
using SonarPlugin.Utility;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace SonarPlugin
{
    public sealed class SonarPluginStub : IDalamudPlugin
    {
        private readonly Lock _pluginLock = new(); // Load and unload lock
        private bool _disposed; // Interlocked

        /// <summary>Sonar name</summary>
        public string Name { get; } = "Sonar";

        /// <summary>Sonar name</summary>
        public string PluginName { get; } = "SonarPlugin";

        /// <summary>Sonar flavor</summary>
        public string? Flavor { get; }

        /// <summary>SonarPlugin's IoC class.</summary>
        private SonarPluginIoC? Plugin;

        private IDalamudPluginInterface PluginInterface { get; }
        private ICommandManager Commands { get; }
        private IPluginLog Logger { get; }

        /// <summary>Chat output funnel, shared with the loaded plugin through the IoC container.</summary>
        public ChatQueue ChatQueue { get; }

        public SonarPluginStub(IDalamudPluginInterface pluginInterface, ICommandManager commands, IChatGui chat, IPluginLog logger, IFramework framework)
        {
            this.PluginInterface = pluginInterface;
            this.Commands = commands;
            this.Logger = logger;
            this.ChatQueue = new(chat, framework, logger);
            
            this.Logger.Debug("Initializing Sonar [Stub]");
            this.PluginInterface = pluginInterface;
            this.PluginInterface.Inject(this);

            try
            {
                var flavor = FlavorUtils.DetermineFlavor(pluginInterface, logger);
                if (!string.IsNullOrWhiteSpace(flavor))
                {
                    this.Logger.Information($"Detected Flavor: {flavor}");
                    this.Name = $"{this.Name}-{flavor}";
                    this.PluginName = $"{this.PluginName}-{flavor}";
                    this.Flavor = flavor;
                }
            }
            catch (Exception ex)
            {
                this.Logger.Error(ex, "Exception occured while getting flavor");
            }

            this.Commands.AddHandler("/sonarload", new CommandInfo(this.SonarLoadCommand) { HelpMessage = "Turn on / enable Sonar", ShowInHelp = false });
            this.Commands.AddHandler("/sonarunload", new CommandInfo(this.SonarUnloadCommand) { HelpMessage = "Turn off / disable Sonar", ShowInHelp = false });
            this.Commands.AddHandler("/sonarreload", new CommandInfo(this.SonarReloadCommand) { HelpMessage = "Reload Sonar", ShowInHelp = false });

            // Constructed synchronously by Dalamud on plugin load; InitializeSonar() blocks on
            // network connect via StartServices(), so it must not run inline here. Same
            // backgrounding pattern already used by SonarLoadCommand below.
            Task.Factory.StartNew(this.InitializeSonar, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        private static string LoadCommandsWarning => CheapLoc.Loc.Localize("SonarLoadCommandsWarning", "WARNING: /sonarload, /sonarunload and /sonarreload are not yet fixed! To disable Sonar use the Dalamud plugin installer; to connect, use \"Connect to Sonar server\" in the Sonar settings.");

        private void SonarLoadCommand(string? _ = null, string? __ = null)
        {
            this.PrintErrorOnFramework(LoadCommandsWarning);
            Task.Factory.StartNew(this.InitializeSonar, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        private void SonarUnloadCommand(string? _ = null, string? __ = null)
        {
            this.PrintErrorOnFramework(LoadCommandsWarning);
            Task.Factory.StartNew(this.DestroySonar, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        private void SonarReloadCommand(string? _ = null, string? __ = null)
        {
            this.PrintErrorOnFramework(LoadCommandsWarning);
#if !DEBUG
            return; // TODO: Remove once fixed
#endif
            Task.Factory.StartNew(this.ReloadSonar, CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        private void InitializeSonar()
        {
            if (Volatile.Read(ref this._disposed)) return;

            lock (this._pluginLock)
            {
                if (this.Plugin is not null) return;
                try
                {
                    this.Logger.Debug("Starting Sonar");
                    this.Plugin = new(this, this.PluginInterface);
                    this.Plugin.StartServices();
                }
                catch (Exception ex)
                {
                    this.Logger.Error(ex, string.Empty);
                    this.ShowError(ex, "initialized", true);

                    if (ex is ContainerException cex && this.Plugin is not null)
                    {
                        this.Logger.Error(cex.TryGetDetails(this.Plugin.Container));
                    }
                    /* Swallow Exception */
                }
            }
        }

        private void DestroySonar()
        {
            lock (this._pluginLock)
            {
                if (this.Plugin is null) return;
                try
                {
                    this.Logger.Debug("Stopping Sonar");
                    if (!this.Plugin.StopServices()) this.Logger.Warning("Timed out waiting for Sonar services to stop; continuing with disposal");
                    this.Plugin.Dispose();
                    this.Plugin = null;
                }
                catch (Exception ex)
                {
                    this.ShowError(ex, "disposed", false);
                    this.Logger.Error(ex, string.Empty);
                    if (ex is ContainerException cex)
                    {
                        this.Logger.Error(cex.TryGetDetails(this.Plugin!.Container));
                    }
                    /* Swallow Exception */
                }
            }
        }

        private void ReloadSonar()
        {
            this.DestroySonar();
            this.InitializeSonar();
        }

        /// <summary>
        /// Queues an error line to be printed on the framework thread. <see cref="IChatGui"/>'s
        /// Print methods enqueue onto a queue that only the framework thread drains, and this
        /// class talks to chat from background tasks (load and unload both run on one). The
        /// queue also keeps consecutive lines in order, which one hop per line would not - see
        /// <c>ChatQueue</c>.
        /// </summary>
        private void PrintErrorOnFramework(string message) => this.ChatQueue.PrintError(message);

        public void ShowError(Exception ex, string action = "initialized", bool isAsync = false)
        {
            var header = $"Sonar could not be {action} {(isAsync ? "in async context" : "")}";
            var dalamud = "Check /xllog for more information";
            var footer = "Sonar may be in an undefined state, a game restart may be required.";
            var contact = "If this problem persist report it to https://discord.gg/K7y24Rr";

            this.Logger.Error(header);
            this.PrintErrorOnFramework(header);

            try { if (ex is AggregateException aex) ex = aex.Flatten(); } catch { /* Swallow */ }
            this.Logger.Error($"{ex}");
            try
            {
                if (ex is ReflectionTypeLoadException rexs)
                {
                    foreach (var rex in rexs.LoaderExceptions.Where(ex => ex is not null))
                    {
                        var rrex = rex;
                        try { if (rrex is AggregateException aex) rrex = aex.Flatten(); } catch { /* Swallow */ }
                        this.Logger.Error($"{rrex}");
                    }
                }
            }
            catch (Exception ex2) { this.Logger.Error(ex2, string.Empty); }
            this.PrintErrorOnFramework(dalamud);

            this.Logger.Error(footer);
            this.PrintErrorOnFramework(footer);

            this.Logger.Error(contact);
            this.PrintErrorOnFramework(contact);
        }

        [SuppressMessage("Minor Code Smell", "S3458", Justification = "Clarity")]
        public void Dispose()
        {
            if (Interlocked.CompareExchange(ref this._disposed, true, false)) return;

            // The commands added in the constructor are removed by Dalamud's plugin-scoped
            // ICommandManager when this plugin's service scope is disposed, after Dispose().
            this.DestroySonar();

            // After DestroySonar, so the report it queues on failure still gets flushed.
            this.ChatQueue.Dispose();

            GC.SuppressFinalize(this);
        }

        ~SonarPluginStub()
        {
            try { this.Dispose(); } catch (Exception ex) { this.Logger.Error(ex, string.Empty); }
        }
    }
}
