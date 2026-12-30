# Alô: o celular vira o microfone do PC, pelo Wi‑Fi

App para Android e Windows que faz do celular um microfone de verdade no computador: Discord, jogos e chamadas
enxergam o **Microfone Alô** como qualquer outro. Sem cabo, sem cadastro, sem driver de terceiros.

![O Alô no Windows: criar o microfone, no ar e mudo](imagens/janelas.png)

**Baixar:** [no site](https://gskruschewsky.github.io/mic-wifi/), com o passo a passo, ou direto: [Alo.exe](https://github.com/GSKruschewsky/mic-wifi/releases/latest/download/Alo.exe) para Windows, [Alo.apk](https://github.com/GSKruschewsky/mic-wifi/releases/latest/download/Alo.apk) para Android

## Do que precisa

- **Windows 11 de 64 bits**, em um PC com entrada de som azul (**Line In**) na placa‑mãe e usando o driver de som do
  próprio Windows. Para ver qual é o seu: Gerenciador de Dispositivos > Controladores de som, vídeo e jogos; tem que aparecer
  "High Definition Audio Device". Com o driver do fabricante (Realtek, por exemplo), ou na maioria dos notebooks, não
  funciona; nesse caso o app avisa e não muda nada.
- **A entrada azul fica ocupada pelo Alô.** Enquanto ele estiver instalado, nada ligado nela por cabo funciona. Se você usa
  essa entrada para um toca‑discos, um videogame ou uma mesa de som, não instale.
- Uma conta de administrador no Windows, para criar o microfone.
- **Android 8 ou mais novo**, na mesma rede do PC.

Até agora foi testado em um único PC: Windows 11 compilação 22000, chip Realtek ALC887 com o driver do próprio Windows.
O app não confere a versão do Windows: em outra, ele pode tentar criar o microfone, não conseguir e desfazer.

## Instalar

1. **No PC:** abra o `Alo.exe`, clique em **Criar microfone** e aceite o pedido de administrador do Windows. O som do PC
   para por alguns segundos e volta sozinho. Em alguns PCs, o app pede para reiniciar e abrir o Alô de novo.
   É só na primeira vez.
2. **No celular:** abra o `Alo.apk`. O Android vai avisar que o app não veio da Play Store; permita e confirme.

O Windows e o navegador também avisam que não conhecem o `Alo.exe`, porque ele não tem assinatura digital.

## Usar

1. Abra o Alô nos dois, na mesma rede. O PC pode estar no cabo; o celular fica no Wi‑Fi.
   Na primeira vez, toque em **Conectar** no celular e permita o microfone: ele já liga junto.
2. No Discord, no jogo ou na chamada, escolha **Microfone Alô** como dispositivo de entrada.
3. Na primeira vez o microfone já está ligado; nas outras, toque em **Ligar microfone**, no celular. Tela laranja = **No ar**.
   Para desligar, toque no microfone.

Com o microfone ligado, pode apagar a tela ou trocar de app: a voz continua.
Para desligar, toque de novo no microfone, use a notificação ou tire o Alô da lista de apps recentes.

Nada sai na caixa de som do PC: a voz vai só para o programa que estiver usando o microfone.

**Mudo:** com o microfone ligado, clique em **Silenciar**, no PC ou no celular. Os dois mudam juntos, e dá para voltar a falar
por qualquer um. Na janela do PC, **Criar atalho de teclado** escolhe um atalho que funciona até com o jogo aberto;
um som curto avisa que mudou. No mudo, nenhuma voz sai do celular.

## Se não funcionar

- **Não conecta:** os dois precisam estar na mesma rede. Rede de visitantes costuma bloquear a conversa entre aparelhos.
  Depois de alguns segundos, o PC oferece digitar o IP, que aparece embaixo, na tela do celular. Desligue a VPN, se tiver.
- **O programa não mostra o Microfone Alô:** feche o programa por completo e abra de novo.
- **O Alô pede para criar o microfone outra vez:** uma atualização do Windows ou da placa de som desfez a criação. É só clicar.
- **"Este PC não aceita o Alô" depois de uma atualização:** ela trocou o driver de som pelo do fabricante. É preciso voltar
  para o "High Definition Audio Device".

## Desfazer

Configurações > Aplicativos > Aplicativos instalados (ou "Aplicativos e recursos", no Windows 11 mais antigo) > **Alô** >
Desinstalar. O microfone some e a entrada azul volta a servir para cabo; às vezes só depois de reiniciar. Se você tinha
escolhido um formato de som para essa entrada, ou desativado a entrada, ajuste de novo no painel de Som.

## Como o microfone é feito

Não há driver de kernel. O Alô usa a entrada **Line In** (azul) da placa‑mãe:

1. deixa essa entrada sempre ativa, mudando a tabela de conectores do driver de som do Windows. Se ela divide o canal de
   gravação com um microfone, troca de lugar com o microfone que tem um canal só para ele. Os microfones de fio continuam
   funcionando, mas passam a dividir o mesmo canal;
2. põe nela o `AloMic.dll`, um componente de áudio (APO) que o serviço de som do Windows carrega e que troca o som do
   conector vazio pela voz do celular.

O que foi mudado fica anotado em `HKLM\SOFTWARE\Alo`, e o registro da criação em `C:\Program Files\Alo\instalacao.txt`.
Se a criação falha, o app desfaz as mudanças no som e deixa só essa pasta, com o registro do que aconteceu. Se ele pedir para
reiniciar ou para liberar o microfone na Privacidade, as mudanças ficam até você terminar ou desinstalar.

O componente não tem assinatura digital. O Windows 11 em que foi testado aceita; outras versões, ou programas
anti‑trapaça de jogos, podem não aceitar.

**Segurança:** a voz vai direto do celular para o PC, sem passar pela internet, mas **não é criptografada** pelo app, só pelo
próprio Wi‑Fi. Evite usar em redes públicas. A conversa entre os dois está descrita em [PROTOCOLO.md](PROTOCOLO.md).

## Compilar

| O quê | Comando | Precisa de |
|---|---|---|
| `pronto\Alo.exe` | `windows\compilar.ps1` | nada: usa o compilador que já vem no Windows |
| `windows\microfone\AloMic.dll` | `windows\microfone\compilar.ps1` | `g++` do MinGW‑w64 de 64 bits |
| `pronto\Alo.apk` | `android\compilar.ps1` | JDK e Android SDK na pasta `ferramentas` |

Para rodar um deles: `powershell -ExecutionPolicy Bypass -File windows\compilar.ps1`

A pasta `ferramentas` não vem no repositório. Para gerar o APK, baixe e extraia assim:

| Arquivo | Deve ficar em |
|---|---|
| [JDK 17 (Temurin)](https://github.com/adoptium/temurin17-binaries/releases/download/jdk-17.0.21.1%2B2/OpenJDK17U-jdk_x64_windows_hotspot_17.0.21.1_2.zip) | `ferramentas\jdk\jdk-17.0.21.1+2` |
| [Android build-tools 36](https://dl.google.com/android/repository/build-tools_r36_windows.zip) | `ferramentas\android-sdk\build-tools\36.0.0` (no zip, a pasta se chama `android-16`) |
| [Android platform 36](https://dl.google.com/android/repository/platform-36_r02.zip) | `ferramentas\android-sdk\platforms\android-36` |

O script do APK cria uma chave de assinatura própria (`android\chave.keystore`) na primeira vez. Ela não vai para o
repositório: guarde a sua, porque sem ela uma versão nova só instala depois de desinstalar a antiga. Pelo mesmo motivo,
um APK compilado por você não atualiza o APK deste repositório.

Para lançar uma versão, publique os dois arquivos com estes mesmos nomes; o site e os links acima passam a baixar os novos:
`gh release create v1.3 pronto/Alo.exe pronto/Alo.apk`

## Pastas

| Pasta | O que tem |
|---|---|
| `pronto` | os dois apps, prontos para usar |
| `windows`, `android` | código de cada app |
| `windows\microfone` | código do componente do microfone, em C++ |
| `docs` | o [site](https://gskruschewsky.github.io/mic-wifi/), publicado pelo GitHub Pages a cada envio para o `main`; `abrir-site.cmd` abre uma cópia na rede de casa, para testar (precisa de Python) |
| `testes` | testes do som e da conversa entre os apps |

O `AloMic.dll` leva um pedaço da biblioteca do compilador MinGW‑w64; os avisos estão em
[LICENCAS-DE-TERCEIROS.txt](LICENCAS-DE-TERCEIROS.txt).
