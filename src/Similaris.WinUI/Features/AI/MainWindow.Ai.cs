using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Similaris.WinUI.Infrastructure.AI;
using Windows.Storage;

namespace Similaris.WinUI;

public sealed partial class MainWindow
{
    private readonly AiModelInstallation aiModels = new(GetAiDataDirectory());
    private CancellationTokenSource? aiDownloadCancellation;
    private string? aiSettingsMessage;
    private int aiDownloadPercent;
    private bool aiWindowClosed;

    private static bool LocalAiHardwareSupported => Avx2.IsSupported && Environment.ProcessorCount >= 4 &&
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >= 8L * 1024 * 1024 * 1024;

    private bool AiAvailable => LocalAiHardwareSupported && aiModels.IsReady;

    private string AiUnavailableKey => LocalAiHardwareSupported ? "ai_activation_required" : "unsupported";

    private static string GetAiDataDirectory()
    {
        try
        {
            return Path.Combine(ApplicationData.Current.LocalFolder.Path, "AiModels", "v1");
        }
        catch (Exception error) when (error is InvalidOperationException or COMException)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Similaris", "AiModels", "v1");
        }
    }

    private async void AiSettingsAction_Click(object sender, RoutedEventArgs e)
    {
        if (aiDownloadCancellation is { } activeDownload)
        {
            activeDownload.Cancel();
            return;
        }
        if (!LocalAiHardwareSupported)
            return;

        aiSettingsMessage = null;
        if (aiModels.IsEnabled)
        {
            await ConfirmAiDisableAsync();
            return;
        }

        using var cancellation = new CancellationTokenSource();
        aiDownloadCancellation = cancellation;
        aiDownloadPercent = 0;
        RefreshAiSettings();
        var progress = new Progress<int>(percent =>
        {
            if (aiWindowClosed || aiDownloadCancellation != cancellation)
                return;
            aiDownloadPercent = percent;
            RefreshAiSettings();
        });
        try
        {
            await aiModels.EnableAsync(progress, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            aiSettingsMessage = "canceled";
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            aiSettingsMessage = "download_error";
        }
        finally
        {
            aiDownloadCancellation = null;
            if (!aiWindowClosed)
                RefreshAiAvailability();
        }
    }

    private async Task ConfirmAiDisableAsync()
    {
        if (runCancellation is not null || editorBusy)
        {
            aiSettingsMessage = "disable_busy";
            RefreshAiSettings();
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = AiText("disable_title"),
            Content = new TextBlock { Text = AiText("disable_confirmation"), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = AiText("disable"),
            CloseButtonText = T("cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        AiSettingsAction.IsEnabled = false;
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || aiWindowClosed)
                return;
            aiModels.Disable();
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            aiSettingsMessage = "disable_error";
        }
        finally
        {
            if (!aiWindowClosed)
                RefreshAiAvailability();
        }
    }

    private void CloseAiSettings()
    {
        aiWindowClosed = true;
        aiDownloadCancellation?.Cancel();
    }

    private void RefreshAiAvailability()
    {
        RefreshAiSettings();
        RefreshCompareAiDescription();
        RefreshEditorControls();
        UpdateEnhanceAiState();
    }

    private void RefreshAiSettings()
    {
        var downloading = aiDownloadCancellation is not null;
        var available = AiAvailable;
        var enabled = aiModels.IsEnabled;
        var installed = aiModels.HasInstalledModels;
        AiSettingsDescription.Text = AiText(available ? "active_description" : installed ? "installed_description" : "description");
        AiSettingsStatus.Text = downloading ? string.Format(AiText("downloading"), aiDownloadPercent)
            : !LocalAiHardwareSupported ? E("unsupported")
            : AiText(aiSettingsMessage ?? (available ? "enabled" : enabled ? "incomplete" : "disabled"));
        AiDownloadProgress.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        AiDownloadProgress.Value = aiDownloadPercent;
        var (icon, label) = downloading ? (Symbol.Cancel, T("cancel"))
            : enabled ? (Symbol.Pause, AiText("disable"))
            : (installed ? Symbol.Play : Symbol.Download, AiText("enable"));
        SetAction(AiSettingsAction, icon, label);
        AiSettingsAction.IsEnabled = downloading || LocalAiHardwareSupported;
        AiModelDetails.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateEnhanceAiState()
    {
        var ready = AiAvailable;
        EnhancementScaleCombo.IsEnabled = EnhancementModelCombo.IsEnabled = ready;
        EnhanceSectionDescriptionText.Text = ready ? T("enhance_section_description") : E(AiUnavailableKey);
        ToolTipService.SetToolTip(EnhancePage, ready ? null : E(AiUnavailableKey));
        if (currentOperation == Models.CoreOperation.Enhance)
            StartButton.IsEnabled = runCancellation is null && ready;
    }

    private void ApplyAiModelCatalogLanguage()
    {
        AiModelsTitle.Text = AiText("models");
        SetAiModelCard(AiDinoCard, Symbol.Find, "DINOv2 Small", "dinov2");
        SetAiModelCard(AiLamaCard, Symbol.Repair, "LaMa", "lama");
        SetAiModelCard(AiStableDiffusionCard, Symbol.Pictures, "Stable Diffusion 1.5 Inpainting", "diffusion");
        SetAiModelCard(AiRealEsrganCard, Symbol.FullScreen, "Real-ESRGAN", "realesrgan");
    }

    private void SetAiModelCard(Expander card, Symbol icon, string name, string key)
    {
        var mutedText = (Style)RootGrid.Resources["MutedText"];
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.Children.Add(new Border
        {
            Style = (Style)RootGrid.Resources["AiModelIconBadge"],
            Child = new SymbolIcon(icon)
        });

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = name,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        text.Children.Add(new TextBlock { Text = AiText(key), Style = mutedText, FontSize = 12 });
        Grid.SetColumn(text, 1);
        header.Children.Add(text);

        card.Header = header;
        card.Content = new TextBlock { Text = AiText(key + "_details"), Style = mutedText };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card, name);
    }

    private string AiText(string key)
    {
        var (english, portuguese, spanish) = AiSettingsText[key];
        return currentLanguage switch { "pt-BR" => portuguese, "es-ES" => spanish, _ => english };
    }

    private static readonly Dictionary<string, (string, string, string)> AiSettingsText = new()
    {
        ["description"] = (
            "Enable AI for image comparison, retouching, and upscaling. The first download is about 4.6 GB. After setup, your images are processed on this device, offline. See Licenses for the model terms.",
            "Ative a IA para comparar, retocar e ampliar imagens. O primeiro download tem cerca de 4,6 GB. Depois, suas imagens são processadas neste computador, offline. Consulte os termos dos modelos em Licenças.",
            "Activa la IA para comparar, retocar y ampliar imágenes. La primera descarga ocupa unos 4,6 GB. Después, las imágenes se procesan en este equipo, sin conexión. Consulta los términos de los modelos en Licencias."),
        ["active_description"] = (
            "Your images are processed on this device. See Licenses for the model terms.",
            "Suas imagens são processadas neste computador. Consulte os termos dos modelos em Licenças.",
            "Tus imágenes se procesan en este equipo. Consulta los términos de los modelos en Licencias."),
        ["installed_description"] = (
            "The models are already on this device. You can enable them again without downloading them.",
            "Os modelos já estão neste computador. Você pode ativá-los novamente sem baixar de novo.",
            "Los modelos ya están en este equipo. Puedes volver a activarlos sin descargarlos de nuevo."),
        ["enable"] = ("Enable", "Ativar", "Activar"),
        ["disable"] = ("Disable", "Desativar", "Desactivar"),
        ["disable_title"] = ("Disable Similaris IA?", "Desativar o Similaris IA?", "¿Desactivar Similaris IA?"),
        ["disable_confirmation"] = (
            "Disabling Similaris IA will delete the models downloaded by the app. Enabling it again will require downloading about 4.6 GB.",
            "Ao desativar o Similaris IA, os modelos baixados pelo aplicativo serão excluídos. Para reativar, você precisará baixar cerca de 4,6 GB novamente.",
            "Al desactivar Similaris IA, se eliminarán los modelos descargados por la aplicación. Para volver a activarla, tendrás que descargar unos 4,6 GB de nuevo."),
        ["enabled"] = ("Enabled. The models are ready to use offline.", "Ativado. Os modelos estão prontos para uso offline.", "Activado. Los modelos están listos para usarse sin conexión."),
        ["disabled"] = ("Disabled.", "Desativado.", "Desactivado."),
        ["incomplete"] = ("The models are incomplete.", "Os modelos estão incompletos.", "Los modelos están incompletos."),
        ["downloading"] = ("Preparing models… {0}%", "Preparando os modelos… {0}%", "Preparando los modelos… {0}%"),
        ["canceled"] = ("Setup canceled. You can try again.", "Configuração cancelada. Você pode tentar novamente.", "Configuración cancelada. Puedes intentarlo de nuevo."),
        ["download_error"] = ("Could not prepare the models. Check your internet connection and available storage, then try again.", "Não foi possível preparar os modelos. Verifique a conexão e o espaço livre e tente novamente.", "No se pudieron preparar los modelos. Comprueba la conexión y el espacio disponible e inténtalo de nuevo."),
        ["disable_error"] = ("Could not remove all models. Try disabling Similaris IA again.", "Não foi possível excluir todos os modelos. Tente desativar o Similaris IA novamente.", "No se pudieron eliminar todos los modelos. Intenta desactivar Similaris IA de nuevo."),
        ["disable_busy"] = ("Wait for the current operation to finish before disabling Similaris IA.", "Aguarde a conclusão da operação atual antes de desativar o Similaris IA.", "Espera a que termine la operación actual antes de desactivar Similaris IA."),
        ["models"] = ("Installed models", "Modelos instalados", "Modelos instalados"),
        ["dinov2"] = (
            "Finds visually similar images in Compare.",
            "Encontra imagens visualmente parecidas em Comparar.",
            "Encuentra imágenes visualmente parecidas en Comparar."),
        ["lama"] = (
            "Removes objects and fills the selected area to match the surroundings.",
            "Remove objetos e preenche a área selecionada de acordo com o entorno.",
            "Elimina objetos y rellena el área seleccionada de acuerdo con el entorno."),
        ["diffusion"] = (
            "Generates content to fill selected areas or extend the edges of an image.",
            "Gera conteúdo para preencher áreas selecionadas ou expandir as bordas da imagem.",
            "Genera contenido para rellenar áreas seleccionadas o ampliar los bordes de la imagen."),
        ["realesrgan"] = (
            "Increases the resolution of photos and illustrations in Enhance.",
            "Aumenta a resolução de fotos e ilustrações em Aprimorar.",
            "Aumenta la resolución de fotos e ilustraciones en Mejorar."),
        ["dinov2_details"] = (
            "Compares visual features such as shapes and textures. Use it to group similar photos, even if they have different file names or sizes. You choose which files to keep.",
            "Compara características como formas e texturas. Use para agrupar fotos parecidas, mesmo que tenham nomes ou tamanhos diferentes. Você escolhe quais arquivos manter.",
            "Compara características como formas y texturas. Úsalo para agrupar fotos parecidas aunque tengan nombres o tamaños distintos. Tú eliges qué archivos conservar."),
        ["lama_details"] = (
            "In Edit → Remove, brush over the object to erase. LaMa uses the surrounding image to reconstruct the selected area. It works best when the surrounding texture is visible.",
            "Em Editar → Remover, pinte sobre o objeto que quer apagar. O LaMa usa o entorno para reconstruir a área selecionada. Funciona melhor quando a textura em volta está visível.",
            "En Editar → Eliminar, pinta sobre el objeto que quieras borrar. LaMa usa el entorno para reconstruir el área seleccionada. Funciona mejor cuando la textura alrededor es visible."),
        ["diffusion_details"] = (
            "In Edit, mark an area to replace or choose a direction to expand. You can describe what should appear. Generating new pixels may take longer than removing an object with LaMa.",
            "Em Editar, marque uma área para substituir ou escolha uma direção para expandir. Você pode descrever o que deve aparecer. Criar novos pixels pode demorar mais do que remover um objeto com LaMa.",
            "En Editar, marca un área para reemplazar o elige una dirección para ampliar. Puedes describir lo que debe aparecer. Crear nuevos píxeles puede tardar más que eliminar un objeto con LaMa."),
        ["realesrgan_details"] = (
            "Choose the photo or illustration model and a scale of 2×, 3×, or 4×. Similaris saves a new PNG and keeps your original. This tool uses a Vulkan-compatible GPU.",
            "Escolha o modelo de foto ou ilustração e uma escala de 2×, 3× ou 4×. O Similaris salva um novo PNG e mantém o original. A ferramenta usa uma placa gráfica compatível com Vulkan.",
            "Elige el modelo de foto o ilustración y una escala de 2×, 3× o 4×. Similaris guarda un nuevo PNG y conserva el original. La herramienta usa una GPU compatible con Vulkan.")
    };
}
