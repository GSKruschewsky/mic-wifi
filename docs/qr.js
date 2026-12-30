/* Gera um QR code pequeno (até 42 letras, correção M), sem depender de nenhum serviço de fora. */
function gerarQR(texto) {
  const dados = new TextEncoder().encode(texto);
  const v = [null, [16, 10], [28, 16], [44, 26]].findIndex(t => t && dados.length <= t[0] - 2);
  if (v < 1) return null;
  const [total, correcao] = [null, [16, 10], [28, 16], [44, 26]][v], n = 17 + 4 * v;

  // Dados: modo byte (0100), tamanho, texto, fim e enchimento
  const bits = [];
  const por = (valor, q) => { for (let i = q - 1; i >= 0; i--) bits.push(valor >> i & 1); };
  por(4, 4); por(dados.length, 8); dados.forEach(b => por(b, 8)); por(0, 4);
  while (bits.length % 8) bits.push(0);
  const bytes = [];
  for (let i = 0; i < bits.length; i += 8) bytes.push(parseInt(bits.slice(i, i + 8).join(''), 2));
  for (let e = 0xEC; bytes.length < total; e ^= 0xEC ^ 0x11) bytes.push(e);

  // Correção de erros (Reed-Solomon em GF(256))
  const vezes = (a, b) => { let r = 0; for (; b; b >>= 1) { if (b & 1) r ^= a; a = a << 1 ^ (a & 128 ? 0x11D : 0); } return r; };
  let gerador = [1];
  for (let i = 0, raiz = 1; i < correcao; i++, raiz = vezes(raiz, 2)) {
    const novo = [...gerador, 0];
    gerador.forEach((g, j) => { novo[j + 1] ^= vezes(g, raiz); });
    gerador = novo;
  }
  const resto = [...bytes, ...Array(correcao).fill(0)];
  for (let i = 0; i < total; i++) { const f = resto[i]; if (f) gerador.forEach((g, j) => { resto[i + j] ^= vezes(g, f); }); }
  const tudo = [...bytes, ...resto.slice(total)];

  // Desenho: m[linha][coluna]; indefinido = espaço para os dados
  const m = Array.from({ length: n }, () => Array(n));
  const alvo = (l, c) => {
    for (let i = -1; i <= 7; i++) for (let j = -1; j <= 7; j++) if (m[l + i] && c + j >= 0 && c + j < n) {
      const d = Math.max(Math.abs(i - 3), Math.abs(j - 3));
      m[l + i][c + j] = d !== 2 && d !== 4;
    }
  };
  alvo(0, 0); alvo(0, n - 7); alvo(n - 7, 0);
  if (v > 1) for (let i = -2; i <= 2; i++) for (let j = -2; j <= 2; j++) m[n - 7 + i][n - 7 + j] = Math.max(Math.abs(i), Math.abs(j)) !== 1;
  for (let i = 8; i < n - 8; i++) m[6][i] = m[i][6] = i % 2 === 0;
  const formato = 0b101010000010010; // correção M, máscara 0
  for (let i = 0; i < 15; i++) {
    const b = !!(formato >> i & 1);
    if (i < 6) m[i][8] = b; else if (i < 8) m[i + 1][8] = b; else if (i === 8) m[8][7] = b; else m[8][14 - i] = b;
    if (i < 8) m[8][n - 1 - i] = b; else m[n - 15 + i][8] = b;
  }
  m[n - 8][8] = true;

  let k = 0;
  for (let c = n - 1, sobe = true; c > 0; c -= 2, sobe = !sobe) {
    if (c === 6) c--;
    for (let i = 0; i < n; i++) {
      const l = sobe ? n - 1 - i : i;
      for (const x of [c, c - 1]) if (m[l][x] === undefined) {
        const b = k < tudo.length * 8 ? tudo[k >> 3] >> 7 - k % 8 & 1 : 0;
        k++;
        m[l][x] = !!(b ^ (l + x) % 2 === 0);
      }
    }
  }
  return m;
}
if (typeof module !== 'undefined') module.exports = gerarQR;
