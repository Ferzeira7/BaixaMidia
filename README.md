# BaixaMidia

App nativo para Windows (C# + WPF) para **baixar**, **converter** e **cortar** vídeos e áudios.
O executável é independente: não precisa de Python, .NET ou FFmpeg instalados no computador de quem vai usar.

## Recursos

- **Baixar**: cole ou arraste um link do YouTube, Instagram, TikTok, Facebook, X, Vimeo e centenas de outros sites (via [yt-dlp](https://github.com/yt-dlp/yt-dlp)).
  - Prévia automática com miniatura, título, canal e duração.
  - Vídeo MP4 com escolha da resolução máxima e opção **Máxima compatibilidade** (H.264 + AAC, abre em qualquer player, TV ou celular).
  - Somente áudio em MP3, M4A, WAV ou Opus.
  - Progresso com tamanho, velocidade e tempo restante (também na barra de tarefas), botão **Cancelar** e **Mostrar arquivo** ao terminar.
- **Cortar**: abra ou arraste um arquivo local, marque início e fim na linha do tempo, digite tempos exatos ou use **Marcar** na posição atual. Salva em MP4 ou MP3.
  - Funciona mesmo com formatos que o player do Windows não abre (MKV, WebM/VP9…): a duração é lida pelo FFprobe.
- **Histórico** dos últimos downloads e recortes, com atalhos para abrir o arquivo ou a pasta.
- **Ajustes**: atualizar o yt-dlp com um clique, sessão do YouTube (navegador ou cookies.txt) e preferências.

Atalhos: `Enter` no campo de link analisa o link · `Esc` cancela · na aba Cortar, `Espaço` reproduz/pausa, `I` marca o início e `O` marca o fim.
Também é possível abrir o app com um arquivo ou link: `BaixaMidia.exe "video.mp4"`.

## Usar

Abra `dist\BaixaMidia.exe` (ou `INICIAR.bat`). Na primeira vez que precisa, o app extrai yt-dlp, FFmpeg e FFprobe para
`%LOCALAPPDATA%\BaixaMidia\tools`. Na primeira consulta ao YouTube, baixa o runtime oficial [Deno](https://deno.com)
e confere o SHA-256 publicado pelo projeto. Preferências e histórico ficam em `%LOCALAPPDATA%\BaixaMidia\settings.json`.

### YouTube pedindo login

Quando o YouTube exige autenticação, o app tenta a sessão local de um navegador instalado (Firefox, Brave, Opera, Vivaldi,
Edge, Chrome…) e lembra o que funcionou. Chrome e Edge recentes protegem os cookies com criptografia ligada ao próprio
navegador, então o Firefox costuma funcionar melhor. Se nada funcionar, exporte um `cookies.txt` da sua própria sessão
e selecione-o em **Ajustes** ([guia oficial](https://github.com/yt-dlp/yt-dlp/wiki/Extractors#exporting-youtube-cookies)).
O app não contorna controles de acesso do serviço.

Se downloads de algum site começarem a falhar, use **Ajustes → Atualizar yt-dlp**.

## Gerar o executável

Precisa do [SDK do .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0). Ele pode ser instalado no sistema ou só
na pasta do projeto:

```powershell
iwr https://dot.net/v1/dotnet-install.ps1 -OutFile dotnet-install.ps1; .\dotnet-install.ps1 -Channel 10.0 -InstallDir .dotnet -NoPath
```

Depois execute `GERAR_EXE.bat`. Ele usa o SDK da pasta `.dotnet`, se existir, ou o `dotnet` do sistema, e publica
`dist\BaixaMidia.exe` (Windows x64, autocontido, arquivo único) com as licenças do FFmpeg ao lado.

Ao clonar o repositório, os executáveis embutidos vêm pelo Git LFS (`git lfs install` antes do `git clone`).

O ícone é gerado por `tools\gerar-icone.ps1` (cria `Assets\AppIcon.ico` e `Assets\AppIcon.png`).

## Estrutura

```
BaixaMidia.Windows/
  MainWindow.xaml(.cs)    interface e fluxo das telas
  App.xaml                tema escuro e estilos
  Services/
    ToolManager.cs        extração segura de yt-dlp/FFmpeg e instalação do Deno
    YtDlpService.cs       chamadas ao yt-dlp, sessão do YouTube e mensagens de erro
    ProcessRunner.cs      execução de processos com cancelamento
    MediaProbe.cs         leitura de duração e faixas com FFprobe
    AppSettings.cs        preferências e histórico
  Assets/                 ícone, yt-dlp.exe e FFmpeg embutidos
tools/gerar-icone.ps1     gera o ícone
```

## Componentes de terceiros

- [yt-dlp](https://github.com/yt-dlp/yt-dlp): Unlicense.
- FFmpeg 9.0.2 Essentials para Windows, build de [gyan.dev](https://www.gyan.dev/ffmpeg/builds/) indicada pela
  [página oficial do FFmpeg](https://ffmpeg.org/download.html), sob GPLv3. O pacote original foi verificado pelo SHA-256
  `4705843ccaaf54257c16ad90f3e952ece33c17df964ecf7bfdbb0f49c7171077`. A licença e as informações de origem/build são
  publicadas junto ao executável; o código-fonte correspondente está em
  [github.com/FFmpeg/FFmpeg, commit 946fcce07b](https://github.com/FFmpeg/FFmpeg/commit/946fcce07b).
- [Deno](https://github.com/denoland/deno): MIT, baixado sob demanda.

## Uso responsável

Baixe somente conteúdo que você tem autorização para salvar. O aplicativo não contorna DRM, paywalls ou controles de acesso.
