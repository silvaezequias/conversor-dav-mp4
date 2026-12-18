# Conversor DAV para MP4

Converte gravações `.dav` de DVRs e câmeras de segurança (Intelbras, Dahua e similares) em vídeos `.mp4` que tocam em qualquer lugar, inclusive no WhatsApp.

Depois de instalado, é só clicar com o botão direito em um arquivo `.dav` no Explorador de Arquivos e escolher **Converter para MP4**.

![Progresso da conversão](docs/progresso.png)

## Download

**[⬇ Baixar o instalador (38,7 MB)](https://github.com/silvaezequias/conversor-dav-mp4/raw/main/download/Instalar%20Conversor%20DAV%20para%20MP4.exe)**

Rode o `Instalar Conversor DAV para MP4.exe` e clique em **Instalar**.

- Não precisa de administrador: instala só para o usuário atual.
- Já vem com tudo, inclusive o ffmpeg. Não precisa de internet nem de outros programas.
- Windows 10 ou 11, 64 bits. No Windows 11, a opção fica em **Mostrar mais opções** no menu do botão direito.
- Para remover: **Configurações > Aplicativos > Conversor DAV para MP4**.
- Instalação silenciosa (para vários PCs): `"Instalar Conversor DAV para MP4.exe" /S`

> **Aviso do Windows (SmartScreen):** o instalador não tem assinatura digital, então o Windows pode mostrar "O Windows protegeu o computador" na primeira vez. Clique em **Mais informações → Executar assim mesmo**.

## Como funciona

- O vídeo convertido é salvo na mesma pasta do `.dav`, com o mesmo nome. Se não der para gravar nessa pasta, o vídeo vai para a pasta **Vídeos**.
- Vídeos em **H.264** são copiados direto: é rápido e não perde qualidade.
- Vídeos em **H.265/HEVC** (o padrão de muitas câmeras) são recodificados para H.264, porque o player do Windows e muitos celulares não abrem HEVC. Uma gravação de 30 minutos leva uns 3 a 4 minutos.
- Selecionou vários arquivos? Todos entram na mesma janela e são convertidos um depois do outro.
- A conversão pode ser pausada e cancelada. Se for cancelada, nenhum arquivo pela metade fica para trás.

## Compartilhar no WhatsApp

Quando a conversão termina, a janela mostra os vídeos com miniatura:

![Conversão concluída](docs/concluido.png)

- **Arraste** o vídeo da janela direto para a conversa do WhatsApp (no aplicativo ou no WhatsApp Web).
- **Enviar no WhatsApp** copia o vídeo e abre o WhatsApp. Depois é só abrir a conversa e apertar **Ctrl+V**.
- **Copiar** copia o vídeo para colar em qualquer lugar.
- **Renomear** (ou **F2**) muda o nome ali mesmo. Clique duplo abre o vídeo.

## Compilar

Não precisa de Visual Studio: o script usa o compilador C# que já vem no Windows (.NET Framework 4.x).

1. Baixe o ffmpeg em [gyan.dev](https://www.gyan.dev/ffmpeg/builds/) (`ffmpeg-release-essentials.zip`) e coloque o `ffmpeg.exe` da pasta `bin` na pasta do projeto.
2. Rode:

   ```powershell
   powershell -ExecutionPolicy Bypass -File build.ps1
   ```

3. O instalador sai em `dist\`.

| Arquivo | O que faz |
| --- | --- |
| `src/App.cs` | O conversor: janela de progresso, fila, ffmpeg, tela de concluído e desinstalação |
| `src/Setup.cs` | O instalador: extrai o programa e o ffmpeg e registra o menu do botão direito |
| `src/Shared.cs` | Constantes e funções usadas pelos dois |
| `make-icon.ps1` | Gera o ícone |
| `build.ps1` | Compila tudo e gera o instalador |

## Créditos

A conversão é feita pelo [FFmpeg](https://ffmpeg.org), distribuído junto com o instalador sob a licença GPL. O build usado é o *essentials* de [gyan.dev](https://www.gyan.dev/ffmpeg/builds/), e o código-fonte do FFmpeg está em [ffmpeg.org](https://ffmpeg.org/download.html).
