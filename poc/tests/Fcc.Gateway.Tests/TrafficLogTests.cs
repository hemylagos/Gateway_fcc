using Fcc.Gateway.Edge;
using Fcc.Gateway.Logging;

namespace Fcc.Gateway.Tests;

public class TrafficLogTests
{
    [Fact]
    public void Con_el_canal_lleno_se_cuentan_los_registros_perdidos()
    {
        var state = new EdgeState();
        var log = new TrafficLog(state);
        var entry = new TrafficEntry(DateTimeOffset.UtcNow, "r", null, null, null, null, "GET", "/", 200, 1, null, null, "t", null);

        for (var i = 0; i < 10_003; i++) log.Write(entry);

        Assert.Equal(3, state.LogDropped);
    }
}
