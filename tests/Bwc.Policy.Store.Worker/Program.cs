using System.Globalization;
using System.Text;
using Bwc.Policy.Store;
using Bwc.Update;

if (args.Length != 5)
{
    Console.Error.WriteLine("Expected store, system folder, barrier folder, worker id and iteration count.");
    return 2;
}

string store = args[0];
string system = args[1];
string barrier = args[2];
string worker = args[3];
int iterations = int.Parse(args[4], CultureInfo.InvariantCulture);
string ready = Path.Combine(barrier, worker + ".ready");
string start = Path.Combine(barrier, "start");
File.WriteAllText(ready, "ready");

DateTime deadline = DateTime.UtcNow.AddSeconds(30);
while (!File.Exists(start))
{
    if (DateTime.UtcNow >= deadline)
    {
        Console.Error.WriteLine("Timed out waiting for the concurrent writer barrier.");
        return 3;
    }

    Thread.Sleep(5);
}

byte[] pair = Encoding.UTF8.GetBytes("worker-" + worker);
var writer = new TemplateStoreWriter(store, system, ProtectedAcl.ForCurrentUser());
try
{
    for (var i = 0; i < iterations; i++)
    {
        writer.WriteTemplate("Shared.admx", pair, "en-US", pair);
    }
}
catch (Exception e)
{
    Console.Error.WriteLine(e);
    return 1;
}

return 0;
