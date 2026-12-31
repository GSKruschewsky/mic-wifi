# Alô: o celular vira o microfone do PC, pelo Wi‑Fi

App para Android e Windows que faz do celular um microfone de verdade no computador: Discord, jogos e chamadas
enxergam o **Microfone Alô** como qualquer outro. Sem cabo e sem cadastro.

![O Alô no Windows: criar o microfone, no ar e os ajustes](imagens/janelas.png)

**Baixar:** [no site](https://alomic.app), com o passo a passo, ou direto: [Alo.exe](https://github.com/GSKruschewsky/mic-wifi/releases/latest/download/Alo.exe) para Windows, [Alo.apk](https://github.com/GSKruschewsky/mic-wifi/releases/latest/download/Alo.apk) para Android

## Do que precisa

- **Windows 10 ou 11 de 64 bits** (no Windows 10, a partir da versão 1809). Serve em computador de mesa e em notebook.
  Foi testado no Windows 11.
- Uma conta de administrador no Windows, para criar o microfone.
- **Android 8 ou mais novo**, na mesma rede do PC.

O microfone no Windows é feito pelo **VB-CABLE**, da VB-Audio, que vem dentro do `Alo.exe`. Ele é um donationware:
dá para usar de graça, e a VB-Audio espera uma doação de quem achar útil, em [www.vb-cable.com](https://www.vb-cable.com);
em empresa ou uso profissional, a licença tem que ser comprada.

## Instalar

1. **No PC:** abra o `Alo.exe`, clique em **Criar microfone** e aceite o pedido de administrador do Windows. Leva alguns
   segundos. Em alguns PCs, o app pede para reiniciar e abrir o Alô de novo. É só na primeira vez.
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

**Ajustes:** o botão de engrenagem, no PC, e o de ajustes, no celular, abrem o **volume** (de 100% a 500%, para quando a
voz chega baixa) e a **redução de ruído**. Quem faz os dois é o celular, antes de mandar a voz; as duas telas mudam juntas e
o celular guarda o que você escolheu. O volume não atrasa a voz, e um limitador não deixa o som estourar. A redução de
ruído usa o redutor do próprio celular, o mesmo das ligações, e pode mudar um pouco o som da voz.

**Fechar a janela:** no PC, fechar a janela deixa o Alô aberto nos ícones perto do relógio, e a voz continua. Se o ícone
não aparecer, clique na setinha **^** ao lado deles: o Windows costuma guardar os ícones novos ali. Para sair de vez,
clique nele com o botão direito e escolha **Sair**. Nos ajustes do PC dá para desligar isso e para ligar
**Abrir com o Windows**, que abre o Alô sozinho, sem mostrar a janela. Nesse caso, deixe o `Alo.exe` numa pasta fixa: se
ele mudar de lugar, abra o Alô uma vez para o Windows saber onde ele está.

## Se não funcionar

- **Não conecta:** os dois precisam estar na mesma rede. Rede de visitantes costuma bloquear a conversa entre aparelhos.
  Depois de alguns segundos, o PC oferece digitar o IP, que aparece embaixo, na tela do celular. Desligue a VPN, se tiver.
- **O programa não mostra o Microfone Alô:** feche o programa por completo e abra de novo.
- **O Alô pede para criar o microfone outra vez:** uma atualização do Windows desfez a criação, ou o VB-CABLE foi
  desinstalado. É só clicar.
- **O som do PC sumiu (logo depois de criar o microfone, ou ao desligar a caixa de som ou o fone):** o Windows passou a
  mandar o som para o cabo, e quem escuta o microfone ouve o PC. Em Configurações > Sistema > Som, escolha de novo sua
  caixa de som ou fone como saída. Com o celular no ar ou no mudo, a janela do Alô avisa em alguns segundos quando isso acontece.
- **Você usava o Alô 1.2.1 ou mais antigo:** o app pede para **Atualizar microfone**. Ele cria o microfone novo e devolve a
  entrada azul (Line In) da placa‑mãe, que volta a servir para cabo. Para os programas é outro microfone: no Discord, no
  jogo ou na chamada, escolha de novo o **Microfone Alô** (agora "Microfone Alô (VB-Audio Virtual Cable)").

## Desfazer

Configurações > Aplicativos > Aplicativos instalados (ou "Aplicativos e recursos", no Windows 10 e no Windows 11 mais antigo) > **Alô** >
Desinstalar. O Microfone Alô e o VB-CABLE que o Alô instalou saem juntos, e o Alô deixa de abrir com o Windows. O Windows
termina a remoção quando o computador reiniciar: reinicie antes de instalar o Alô de novo.
Se o VB-CABLE já estava no PC antes do Alô, ele fica como estava.

Se o cabo só sair ao reiniciar, o Windows continua guardando uma cópia do driver dele, desligada e sem uso.

## Como o microfone é feito

O microfone é o **VB-CABLE**, um driver de áudio virtual da VB-Audio Software, com a assinatura que o Windows exige.
O `Alo.exe` leva o pacote original da VB-Audio (versão 3.5.2.0), sem nenhuma alteração. Ao clicar em **Criar microfone**, o Alô:

1. roda o instalador da própria VB-Audio, uma vez só;
2. confere que o som do PC continua saindo e entrando por onde estava, porque o Windows costuma passar a usar um aparelho
   de som novo sozinho;
3. dá à ponta de gravação do cabo o nome **Microfone Alô** e testa se o som passa.

Durante o uso, o Alô toca a voz do celular numa ponta do cabo, e o Discord ou o jogo escutam na outra.

O que aparece no Windows depois disso:

- nos microfones, **Microfone Alô (VB-Audio Virtual Cable)**;
- nas saídas de som, **CABLE Input** e **CABLE In 16ch** (alguns programas mostram a primeira como
  **Alto-falantes (VB-Audio Virtual Cable)**). São a ponta em que o Alô fala: não escolha como saída do PC nenhuma que tenha
  "VB-Audio Virtual Cable" no nome, senão o som do PC vai para o microfone;
- em Aplicativos instalados, o **Alô** e o **VBCABLE, The Virtual Audio Cable**. Para desfazer, desinstale o Alô, que tira os dois.

Se o PC já tinha o VB-CABLE, o Alô usa o que está lá, sem instalar, renomear nem remover nada: só ativa uma ponta do cabo
que estivesse desativada e toca por ele um tom de teste curto e baixo. Nesse caso o microfone aparece com o nome que já
tinha (o normal é **CABLE Output**).

O que o Alô fez fica anotado em `HKLM\SOFTWARE\Alo`, e o registro da criação em `C:\Program Files\Alo\instalacao.txt`.

O VB-CABLE é da VB-Audio Software, não do Alô, e os dois não têm ligação. O aviso completo está em
[LICENCAS-DE-TERCEIROS.txt](LICENCAS-DE-TERCEIROS.txt).

**Segurança:** a voz vai direto do celular para o PC, sem passar pela internet, mas **não é criptografada** pelo app, só pelo
próprio Wi‑Fi. Evite usar em redes públicas. A conversa entre os dois está descrita em [PROTOCOLO.md](PROTOCOLO.md).

## Compilar

| O quê | Comando | Precisa de |
|---|---|---|
| `pronto\Alo.exe` | `windows\compilar.ps1` | nada: usa o compilador que já vem no Windows |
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
`gh release create vX.Y.Z pronto/Alo.exe pronto/Alo.apk`

## Pastas

| Pasta | O que tem |
|---|---|
| `pronto` | os dois apps, prontos para usar |
| `windows`, `android` | código de cada app |
| `windows\vb-cable` | o pacote do VB-CABLE, como a VB-Audio publica; vai dentro do `Alo.exe` |
| `docs` | o [site](https://alomic.app), publicado pelo GitHub Pages a cada envio para o `main`; `abrir-site.cmd` abre uma cópia na rede de casa, para testar (precisa de Python) |
| `testes` | testes do som e da conversa entre os apps |

O VB-CABLE é um donationware da VB-Audio Software ([www.vb-cable.com](https://www.vb-cable.com)); o aviso está em
[LICENCAS-DE-TERCEIROS.txt](LICENCAS-DE-TERCEIROS.txt).
