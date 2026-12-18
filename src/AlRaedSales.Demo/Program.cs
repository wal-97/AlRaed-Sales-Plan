using AlRaedSales.Demo;

// Demo data tool. Never run by the program, and only ever against the separate database AlRaedSales_Demo:
//   dotnet run --project src/AlRaedSales.Demo -- seed        creates the database if missing and adds the demo data
//   dotnet run --project src/AlRaedSales.Demo -- scenarios   runs the acceptance scenarios on it and prints the numbers
//   dotnet run --project src/AlRaedSales.Demo -- remove --yes  drops the demo database (nothing else is touched)
// The program opens the demo database with:  set ALRAED_DATABASE=AlRaedSales_Demo  (sign in as demo / Demo@1234).
var command = args.FirstOrDefault()?.ToLowerInvariant();
var tool = new DemoTool(Environment.GetEnvironmentVariable("ALRAED_DEMO_SERVER") ?? ".");
try
{
    switch (command)
    {
        case "seed": await tool.Seed(); break;
        case "scenarios": await tool.Scenarios(); break;
        case "remove":
            if (!args.Contains("--yes"))
            {
                Console.WriteLine($"This drops the whole database {DemoTool.Database}. Run again with --yes to confirm.");
                return 2;
            }
            await tool.Remove();
            break;
        default:
            Console.WriteLine("usage: seed | scenarios | remove --yes   (database: " + DemoTool.Database + ")");
            return 2;
    }
    return 0;
}
catch (DemoException ex)
{
    Console.Error.WriteLine("demo: " + ex.Message);
    return 1;
}
