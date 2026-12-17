using Argos.UI;

namespace Argos
{
    internal static class Program
    {
        /// <summary>
        /// Uso: Argos.exe [receta.json] [--inspeccion]
        /// Con --inspeccion la app abre directamente en modo inspección (acceso directo para operadores).
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            ApplicationConfiguration.Initialize();
            var form = new MainForm();
            var recipe = args.FirstOrDefault(a => a.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
            bool inspect = args.Any(a => a.Equals("--inspeccion", StringComparison.OrdinalIgnoreCase));
            if (recipe is not null && File.Exists(recipe))
                form.Shown += (_, _) => form.LoadRecipe(Path.GetFullPath(recipe), inspect);
            Application.Run(form);
        }
    }
}
