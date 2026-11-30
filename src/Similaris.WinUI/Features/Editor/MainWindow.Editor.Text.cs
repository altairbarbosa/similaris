using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Similaris.WinUI;

public sealed partial class MainWindow
{
    private void ApplyEditorLanguage()
    {
        EditNavItem.Content = E("edit");
        SetAction(EditorOpen, Symbol.OpenFile, E("open"));
        SetEditorIconLabel(EditorUndo, E("undo"));
        SetEditorIconLabel(EditorRestore, E("restore"));
        SetAction(EditorSave, Symbol.Save, E("save"));
        SetEditorIconLabel(EditorColorsTab, E("colors"));
        SetEditorIconLabel(EditorCropTab, E("crop"));
        SetEditorIconLabel(EditorRemoveTab, E("remove"));
        SetEditorIconLabel(EditorExpandTab, E("expand"));
        EditorBrightness.Header = E("brightness");
        EditorContrast.Header = E("contrast");
        EditorSaturation.Header = E("saturation");
        EditorTemperature.Header = E("temperature");
        EditorSharpness.Header = E("sharpness");
        SetEditorIconLabel(EditorApplyColors, E("apply_colors"));
        EditorCropHint.Text = E("crop_hint");
        SetEditorIconLabel(EditorApplyCrop, E("crop"));
        SetEditorIconLabel(EditorRotate, E("rotate"));
        EditorRemoveHint.Text = E("remove_hint");
        EditorBrushSize.Header = E("brush");
        SetEditorIconLabel(EditorClearMask, E("clear_mask"));
        SetEditorIconLabel(EditorRemoveQuick, E("quick_fill"));
        SetEditorIconLabel(EditorRemoveAi, E("similaris_ai"));
        SetEditorIconLabel(EditorGenerate, E("generate"));
        EditorExpandHint.Text = E("expand_hint");
        EditorDirection.Header = E("direction");
        EditorExpansion.Header = E("expansion");
        EditorAllSides.Content = E("all");
        EditorLeftSide.Content = E("left");
        EditorRightSide.Content = E("right");
        EditorTopSide.Content = E("top");
        EditorBottomSide.Content = E("bottom");
        SetEditorIconLabel(EditorExpandQuick, E("mirror"));
        SetEditorIconLabel(EditorOutpaint, E("outpaint"));
        EditorPrompt.Header = E("prompt");
        SetEditorIconLabel(EditorAdvanced, E("advanced"));
        EditorSteps.Header = E("steps");
        EditorGuidance.Header = E("guidance");
        EditorSeed.Header = E("seed");
        SetEditorIconLabel(EditorCancel, T("cancel"));
        SetEditorIconLabel(EditorCloseOptions, T("close"));
        SetEditorIconLabel(EditorPanTab, E("pan"));
        SetEditorIconLabel(EditorZoomIn, E("zoom_in"));
        SetEditorIconLabel(EditorZoomOut, E("zoom_out"));
        SetEditorIconLabel(EditorFit, E("fit"));
        EditorOptionsTitle.Text = E(editorTool);
        SetEditorStatus(editorStatusKey);
        RefreshEditorControls();
    }

    private static void SetEditorIconLabel(Control control, string label)
    {
        AutomationProperties.SetName(control, label);
        ToolTipService.SetToolTip(control, label);
    }

    private string E(string key)
    {
        var text = EditorText[key];
        return currentLanguage switch
        {
            "pt-BR" => text.Portuguese,
            "es-ES" => text.Spanish,
            _ => text.English
        };
    }

    private static readonly Dictionary<string, (string English, string Portuguese, string Spanish)> EditorText = new()
    {
        ["edit"] = ("Edit", "Editar", "Editar"),
        ["description"] = ("Crop, adjust colors, or touch up your images on this computer.", "Recorte, ajuste as cores ou retoque suas imagens neste computador.", "Recorta, ajusta los colores o retoca tus imágenes en este equipo."),
        ["open"] = ("Open image", "Abrir imagem", "Abrir imagen"),
        ["undo"] = ("Undo", "Desfazer", "Deshacer"),
        ["restore"] = ("Restore original", "Restaurar original", "Restaurar original"),
        ["restored"] = ("The original image was restored.", "A imagem original foi restaurada.", "Se restauró la imagen original."),
        ["show_original"] = ("Show original", "Ver original", "Ver original"),
        ["show_edit"] = ("Show edit", "Ver edição", "Ver edición"),
        ["original_preview"] = ("Showing the original image.", "Mostrando a imagem original.", "Mostrando la imagen original."),
        ["save"] = ("Save a copy", "Salvar cópia", "Guardar copia"),
        ["empty"] = ("Open an image to start editing.", "Abra uma imagem para começar a editar.", "Abre una imagen para empezar a editar."),
        ["ready"] = ("Your changes are shown in the preview.", "Veja suas alterações na prévia.", "Revisa los cambios en la vista previa."),
        ["saved"] = ("Your copy was saved.", "Sua cópia foi salva.", "Se guardó tu copia."),
        ["save_original"] = ("Choose a different name or folder to keep the original.", "Escolha outro nome ou pasta para preservar o original.", "Elige otro nombre o carpeta para conservar el original."),
        ["error"] = ("The edit could not be completed. Check the image or model files and try again.", "Não foi possível concluir. Confira a imagem ou os arquivos do modelo e tente novamente.", "No se pudo completar la edición. Revisa la imagen o los archivos del modelo e inténtalo de nuevo."),
        ["canceled"] = ("Editing canceled.", "Edição cancelada.", "Edición cancelada."),
        ["working"] = ("Working on your image…", "Editando sua imagem…", "Editando tu imagen…"),
        ["generating"] = ("Generating the fill on this computer. This may take a while.", "Gerando o preenchimento neste computador. Isso pode levar algum tempo.", "Generando el relleno en este equipo. Esto puede tardar un poco."),
        ["colors"] = ("Colors", "Cores", "Colores"),
        ["pan"] = ("Move around the image", "Mover pela imagem", "Desplazarse por la imagen"),
        ["zoom_in"] = ("Zoom in", "Aumentar zoom", "Acercar"),
        ["zoom_out"] = ("Zoom out", "Diminuir zoom", "Alejar"),
        ["fit"] = ("Fit image to view", "Ajustar imagem à tela", "Ajustar imagen a la vista"),
        ["crop"] = ("Crop", "Recortar", "Recortar"),
        ["remove"] = ("Remove", "Remover", "Eliminar"),
        ["expand"] = ("Expand", "Expandir", "Ampliar"),
        ["brightness"] = ("Brightness", "Brilho", "Brillo"),
        ["contrast"] = ("Contrast", "Contraste", "Contraste"),
        ["saturation"] = ("Saturation", "Saturação", "Saturación"),
        ["temperature"] = ("Color warmth", "Temperatura da cor", "Temperatura del color"),
        ["sharpness"] = ("Sharpness", "Nitidez", "Nitidez"),
        ["apply_colors"] = ("Apply colors", "Aplicar cores", "Aplicar colores"),
        ["crop_hint"] = ("Drag over the part of the image you want to keep.", "Arraste sobre a parte da imagem que você quer manter.", "Arrastra sobre la parte de la imagen que quieres conservar."),
        ["rotate"] = ("Rotate 90°", "Girar 90°", "Girar 90°"),
        ["remove_hint"] = ("Paint over what you want to remove. Quick fill works best on small areas.", "Pinte sobre o que deseja remover. O preenchimento rápido funciona melhor em áreas pequenas.", "Pinta sobre lo que quieres eliminar. El relleno rápido funciona mejor en áreas pequeñas."),
        ["brush"] = ("Brush size", "Tamanho do pincel", "Tamaño del pincel"),
        ["clear_mask"] = ("Clear marks", "Limpar marcações", "Borrar marcas"),
        ["quick_fill"] = ("Quick fill", "Preencher rápido", "Relleno rápido"),
        ["generate"] = ("Generate fill", "Gerar preenchimento", "Generar relleno"),
        ["similaris_ai"] = ("Similaris IA", "Similaris IA", "Similaris IA"),
        ["expand_hint"] = ("Choose which edges to extend. The quick option mirrors the image at the edges.", "Escolha quais bordas ampliar. A opção rápida espelha a imagem nas bordas.", "Elige qué bordes ampliar. La opción rápida refleja la imagen en los bordes."),
        ["direction"] = ("Edges to expand", "Bordas a ampliar", "Bordes a ampliar"),
        ["expansion"] = ("Expansion per edge (%)", "Expansão por borda (%)", "Ampliación por borde (%)"),
        ["all"] = ("All edges", "Todas as bordas", "Todos los bordes"),
        ["left"] = ("Left", "Esquerda", "Izquierda"),
        ["right"] = ("Right", "Direita", "Derecha"),
        ["top"] = ("Top", "Superior", "Superior"),
        ["bottom"] = ("Bottom", "Inferior", "Inferior"),
        ["mirror"] = ("Mirror edges", "Espelhar bordas", "Reflejar bordes"),
        ["outpaint"] = ("Expand with AI", "Expandir com IA", "Ampliar con IA"),
        ["unsupported"] = ("Similaris IA needs at least 8 GB of usable memory and a compatible processor with four logical cores and AVX2.", "O Similaris IA exige pelo menos 8 GB de memória utilizável e um processador compatível com quatro núcleos lógicos e AVX2.", "Similaris IA requiere al menos 8 GB de memoria utilizable y un procesador compatible con cuatro núcleos lógicos y AVX2."),
        ["ai_activation_required"] = ("Enable Similaris IA in Settings to use this tool.", "Ative o Similaris IA em Configurar para usar esta ferramenta.", "Activa Similaris IA en Configurar para usar esta herramienta."),
        ["model_ready"] = ("The local AI model is ready to use.", "O modelo de IA local está pronto para uso.", "El modelo de IA local está listo para usar."),
        ["prompt"] = ("Describe what should appear (optional)", "Descreva o que deve aparecer (opcional)", "Describe lo que debe aparecer (opcional)"),
        ["advanced"] = ("Advanced options", "Opções avançadas", "Opciones avanzadas"),
        ["steps"] = ("Generation steps", "Passos de geração", "Pasos de generación"),
        ["guidance"] = ("How closely to follow the description", "Fidelidade à descrição", "Fidelidad a la descripción"),
        ["seed"] = ("Variation number (−1 for random)", "Número da variação (−1 para aleatória)", "Número de variación (−1 para aleatoria)"),
    };
}
