"""Console output translations for media operations."""

from __future__ import annotations


OUTPUT_TRANSLATIONS = {
    "en-US": {
        "  imagem:": "  image:", "  vídeo:": "  video:", "Pasta inexistente:": "Folder does not exist:",
        "deve estar entre": "must be between", "Conversão solicitada:": "Requested conversion:",
        "imagens para JPG": "images to JPG", "vídeos para MP4": "videos to MP4",
        "Simulação: os originais seriam preservados e os resultados iriam para": "Simulation: originals would be preserved and results would go to",
        "Convertendo arquivos para": "Converting files to", "Conversões concluídas:": "Conversions completed:",
        "imagem(ns)": "image(s)", "vídeo(s)": "video(s)", "Falharam": "Failed:",
        "conversão(ões):": "conversion(s)", "Use --aplicar para realizar as conversões.": "Use --apply to perform the conversions.",
        "Nenhuma imagem compatível encontrada.": "No compatible images found.", "renomear as imagens": "rename images",
        "criar": "create", "Simulação:": "Simulation:", "Use --aplicar para realizar as alterações.": "Use --apply to make changes.",
        "Renomeadas": "Renamed", "imagens.": "images.", "Analisando": "Analyzing",
        "imagens em": "images in", "processadas": "processed", "Encontrados": "Found", "grupos e": "groups and",
        "arquivos repetidos.": "duplicate files.", "Grupo": "Group", "manter": "keep", "separar": "separate",
        "Aviso:": "Warning:", "arquivo(s) não puderam ser lidos:": "file(s) could not be read:",
        "Simulação concluída.": "Simulation completed.", "Concluído:": "Completed:", "repetida(s) movida(s) para": "duplicate(s) moved to",
        "exige uma opção --converter-*.": "requires a --convert-* option.",
        "Reutilizando o resultado da última simulação; nenhuma nova comparação é necessária.": "Reusing the last simulation result; no new comparison is required.",
        "Relatório criado em": "Report created at",
        "Comparando imagens:": "Comparing images:", "pares verificados": "pairs checked",
        "Melhorando imagens para": "Enhancing images into", "Melhoria concluída:": "Enhancement completed:",
        "imagem(ns) melhorada(s).": "enhanced image(s).", "  imagem melhorada:": "  enhanced image:",
        "Progresso da melhoria:": "Enhancement progress:", "processando": "processing",
        "preparando a imagem": "preparing image", "Real-ESRGAN em execução": "Real-ESRGAN is running",
        "validando o resultado": "validating result", "arquivo salvo": "file saved",
        "etapa concluída": "step completed", "falha em": "failed on",
        "Falha na conversão de": "Conversion failed for",
        "ffmpeg não encontrado.": "ffmpeg was not found.",
        "Verifique se o ffmpeg está instalado ou incluído no Similaris.": "Verify that ffmpeg is installed or included with Similaris.",
        "ffmpeg falhou com código": "ffmpeg failed with code",
    },
    "es-ES": {
        "  imagem:": "  imagen:", "  vídeo:": "  vídeo:", "Pasta inexistente:": "La carpeta no existe:",
        "deve estar entre": "debe estar entre", "Conversão solicitada:": "Conversión solicitada:",
        "imagens para JPG": "imágenes a JPG", "vídeos para MP4": "vídeos a MP4",
        "Simulação: os originais seriam preservados e os resultados iriam para": "Simulación: se conservarían los originales y los resultados irían a",
        "Convertendo arquivos para": "Convirtiendo archivos a", "Conversões concluídas:": "Conversiones completadas:",
        "imagem(ns)": "imagen(es)", "vídeo(s)": "vídeo(s)", "Falharam": "Fallaron",
        "conversão(ões):": "conversión(es):", "Use --aplicar para realizar as conversões.": "Use --apply para realizar las conversiones.",
        "Nenhuma imagem compatível encontrada.": "No se encontraron imágenes compatibles.", "renomear as imagens": "renombrar las imágenes",
        "criar": "crear", "Simulação:": "Simulación:", "Use --aplicar para realizar as alterações.": "Use --apply para realizar los cambios.",
        "Renomeadas": "Renombradas", "imagens.": "imágenes.", "Analisando": "Analizando",
        "imagens em": "imágenes en", "processadas": "procesadas", "Encontrados": "Encontrados", "grupos e": "grupos y",
        "arquivos repetidos.": "archivos duplicados.", "Grupo": "Grupo", "manter": "conservar", "separar": "separar",
        "Aviso:": "Aviso:", "arquivo(s) não puderam ser lidos:": "archivo(s) no se pudieron leer:",
        "Simulação concluída.": "Simulación completada.", "Concluído:": "Completado:", "repetida(s) movida(s) para": "duplicado(s) movido(s) a",
        "exige uma opção --converter-*.": "requiere una opción --convert-*.",
        "Reutilizando o resultado da última simulação; nenhuma nova comparação é necessária.": "Reutilizando el resultado de la última simulación; no se requiere una nueva comparación.",
        "Relatório criado em": "Informe creado en",
        "Comparando imagens:": "Comparando imágenes:", "pares verificados": "pares comprobados",
        "Melhorando imagens para": "Mejorando imágenes en", "Melhoria concluída:": "Mejora completada:",
        "imagem(ns) melhorada(s).": "imagen(es) mejorada(s).", "  imagem melhorada:": "  imagen mejorada:",
        "Progresso da melhoria:": "Progreso de mejora:", "processando": "procesando",
        "preparando a imagem": "preparando imagen", "Real-ESRGAN em execução": "Real-ESRGAN está en ejecución",
        "validando o resultado": "validando resultado", "arquivo salvo": "archivo guardado",
        "etapa concluída": "etapa completada", "falha em": "falló en",
        "Falha na conversão de": "Falló la conversión de",
        "ffmpeg não encontrado.": "No se encontró ffmpeg.",
        "Verifique se o ffmpeg está instalado ou incluído no Similaris.": "Verifique que ffmpeg esté instalado o incluido con Similaris.",
        "ffmpeg falhou com código": "ffmpeg falló con código",
    },
}


def localized_print(language: str, *values: object, **kwargs: object) -> None:
    text = " ".join(str(value) for value in values)
    for source, translation in OUTPUT_TRANSLATIONS.get(language, {}).items():
        text = text.replace(source, translation)
    kwargs.setdefault("flush", True)
    print(text, **kwargs)
