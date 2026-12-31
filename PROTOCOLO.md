# Conversa entre o celular e o PC

UDP, números em big-endian. O celular escuta na porta **48710**; o PC usa uma porta qualquer e sempre fala
primeiro, então o Firewall do Windows trata o que volta como resposta.

Todo pacote começa com `ALO1` (4 bytes) e o tipo (1 byte). *Nome* é 1 byte de tamanho + texto UTF-8 (até 64 bytes).

| Tipo | Sentido | Conteúdo | Quando |
|---|---|---|---|
| 1 DISCOVER | PC → rede | – | a cada 1 s enquanto procura (broadcast; de vez em quando, endereço por endereço) |
| 2 HERE | celular → PC | ocupado (1), nome | resposta ao DISCOVER |
| 3 HELLO | PC → celular | perguntar de novo (1), id do PC (16), nome, situação do PC (1) | a cada 0,5 s até conectar, depois a cada 1 s, e na hora em que a situação do PC muda |
| 4 STATE | celular → PC | situação (1), microfone ligado (1), nome, mudo (1), último pedido de mudo atendido (1) | resposta ao HELLO e ao MUTE, e quando o microfone ou o mudo muda |
| 5 AUDIO | celular → PC | número do quadro (4), 480 amostras PCM 16 bits little-endian | a cada 10 ms com o microfone ligado, sem mudo e com o PC pronto (situação do PC 0) |
| 6 BYE | os dois | id do PC (16), só no sentido PC → celular | ao fechar |
| 7 MUTE | PC → celular | número do pedido (1), mudo (1), id do PC (16) | ao silenciar ou voltar a falar pelo PC; repete a cada 0,25 s até o STATE trazer o mesmo número |

Situação: 0 esperando a pessoa aceitar, 1 conectado, 2 recusado, 3 ocupado com outro PC.

Situação do PC: 0 pronto para ouvir, 1 falta criar o microfone do Windows, 2 outro programa está segurando o
microfone, 3 não vai ouvir por outro motivo (esperando reiniciar, ou o PC não aceita o Alô). Fora do 0, o celular não
diz "No ar" e não manda a voz; quando volta a 0, a voz começa sozinha. O celular trata qualquer valor que não conheça
como o 3. O campo não existe até o Alô 1.3.0 do PC (sem ele, vale 0), e o Alô do celular até a 1.2 não lê nada depois
do nome.

Quem guarda o mudo é o celular, e ligar o microfone sempre começa sem mudo. O PC numera os pedidos em ordem
crescente (dá a volta em 255), a partir do último que o celular atendeu; o celular ignora os repetidos e os atrasados. Os dois campos
do fim do STATE não existem no Alô 1.1; sem eles, o PC cala a voz só do lado dele.

Sem resposta por 4 s (PC) ou 5 s (celular), a conexão é dada como perdida e a busca recomeça.

O áudio é 48 kHz mono sem compressão (cerca de 0,8 Mbit/s) e **não é criptografado** além do que o próprio Wi-Fi já faz.

# Como a voz chega ao microfone do Windows

O microfone é o VB-CABLE, da VB-Audio: um cabo de som virtual, com uma ponta que aparece nas saídas de som
(“CABLE Input”) e outra nos microfones (“Microfone Alô”). O que toca numa sai na outra.

O app abre a ponta de saída pela API de som comum do Windows (WASAPI, modo compartilhado, 48 kHz, avisado por evento) e
mantém ali cerca de 20 ms de som. O programa que usa o microfone grava na outra ponta, como de qualquer microfone.

O app só fala no cabo com o celular conectado e o microfone ligado; fora disso o microfone fica em silêncio. No mudo,
ele continua falando, mas silêncio. Com mais de um usuário do Windows com o Alô aberto, só um fala de cada vez
(trava `Global\AloNoAr`).
