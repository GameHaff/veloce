using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.Logging;
using Veloce.Core.Models;

namespace Veloce.GameDetection.Discovery;

public interface IGameScanner
{
    string LauncherName { get; }
    Task<List<GameProfile>> ScanAsync(CancellationToken ct = default);
}
