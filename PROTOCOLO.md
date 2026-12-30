# Conversa entre o celular e o PC

UDP, números em big-endian. O celular escuta na porta **48710**; o PC usa uma porta qualquer e sempre fala
primeiro, então o Firewall do Windows trata o que volta como resposta.

Todo pacote começa com `ALO1` (4 bytes) e o tipo (1 byte). *Nome* é 1 byte de tamanho + texto UTF-8 (até 64 bytes).

| Tipo | Sentido | Conteúdo | Quando |
|---|---|---|---|
| 1 DISCOVER | PC → rede | – | a cada 1 s enquanto procura (broadcast; de vez em quando, endereço por endereço) |
| 2 HERE | celular → PC | ocupado (1), nome | resposta ao DISCOVER |
| 3 HELLO | PC → celular | perguntar de novo (1), id do PC (16), nome | a cada 0,5 s até conectar, depois a cada 1 s |
| 4 STATE | celular → PC | situação (1), microfone ligado (1), nome, mudo (1), último pedido de mudo atendido (1) | resposta ao HELLO e ao MUTE, e quando o microfone ou o mudo muda |
| 5 AUDIO | celular → PC | número do quadro (4), 480 amostras PCM 16 bits little-endian | a cada 10 ms com o microfone ligado e sem mudo |
| 6 BYE | os dois | id do PC (16), só no sentido PC → celular | ao fechar |
| 7 MUTE | PC → celular | número do pedido (1), mudo (1), id do PC (16) | ao silenciar ou voltar a falar pelo PC; repete a cada 0,25 s até o STATE trazer o mesmo número |

Situação: 0 esperando a pessoa aceitar, 1 conectado, 2 recusado, 3 ocupado com outro PC.

Quem guarda o mudo é o celular, e ligar o microfone sempre começa sem mudo. O PC numera os pedidos em ordem
crescente (dá a volta em 255), a partir do último que o celular atendeu; o celular ignora os repetidos e os atrasados. Os dois campos
do fim do STATE não existem no Alô 1.1; sem eles, o PC cala a voz só do lado dele.

Sem resposta por 4 s (PC) ou 5 s (celular), a conexão é dada como perdida e a busca recomeça.

O áudio é 48 kHz mono sem compressão (cerca de 0,8 Mbit/s) e **não é criptografado** além do que o próprio Wi-Fi já faz.

# Conversa entre o Alô e o microfone do Windows

O `AloMic.dll` roda dentro do serviço de som (`audiodg.exe`) e cria a memória `Global\AloMicrofone`; o app abre e escreve.
Ela só passa a existir quando algum programa abre o microfone, então o app tenta abri-la de novo até conseguir.

| Posição | Tipo | Quem escreve | O que é |
|---|---|---|---|
| 0, 4, 8 | uint32 | componente | marca `ALOM`, versão 1, capacidade 16384 |
| 12 | int32 | componente | qual fluxo marca o ritmo, quando há mais de um programa ouvindo |
| 16 | int64 | app | total de amostras escritas |
| 24 | int64 | componente | total de amostras já tocadas para os programas |
| 32 | int64 | app | hora do último sinal de vida (`GetTickCount64`) |
| 40 | int64 | componente | idem, do lado do Windows: recente = alguém está ouvindo |
| 48 | int64 | app | qual `Alo.exe` está escrevendo (0 = nenhum); outro só assume se o sinal da posição 32 parar por 500 ms |
| 64 | float × 16384 | app | anel com a voz, 48 kHz mono |

A cada bloco o componente avisa pelo evento `Global\AloMicrofoneRitmo`, e o app mantém cerca de 30 ms de folga.
