(() => {
  const raiz = document.documentElement, $ = id => document.getElementById(id);

  // Em qual aparelho a pessoa está
  const ua = navigator.userAgent;
  const aparelho = /Android/i.test(ua) ? 'android' : /iPhone|iPad/i.test(ua) ? 'iphone' : /Windows/i.test(ua) ? 'windows' : '';
  if (aparelho) raiz.classList.add('em-' + aparelho);
  if (aparelho === 'iphone') document.querySelector('.iphone').hidden = false;

  // Versão e tamanhos, direto da última versão publicada. Os botões já apontam sempre para ela.
  (async () => {
    try {
      const r = await fetch('https://api.github.com/repos/GSKruschewsky/mic-wifi/releases/latest');
      if (!r.ok) return;
      const { tag_name, assets } = await r.json();
      $('versao').textContent = ', versão ' + tag_name.replace(/^v/, '');
      document.querySelectorAll('[data-tamanho]').forEach(e => {
        const arquivo = assets.find(a => a.name === e.dataset.tamanho);
        if (arquivo) e.textContent = `, ${Math.round(arquivo.size / 1000)} KB`;
      });
    } catch { /* sem resposta do GitHub, a página só não mostra esses detalhes */ }
  })();

  // Demonstração: o "ô" funciona como o botão do app
  const ondas = [...$('ondas').children], bola = $('bola'), botao = $('mic'), estado = $('estado');
  const parado = matchMedia('(prefers-reduced-motion: reduce)');
  let noAr = false, voz = 0, quadro = 0, inicio = 0;

  function fala(t) { // imita o ritmo de alguém falando: sílabas dentro de frases
    const frase = Math.max(0, Math.sin(t * 1.1) + .55), silaba = .5 + .5 * Math.sin(t * 17 + 2 * Math.sin(t * 5));
    return Math.min(1, frase * silaba);
  }

  function animar(agora) {
    const t = (agora - inicio) / 1000, meta = noAr ? fala(t) : 0;
    voz += (meta - voz) * (meta > voz ? .4 : .14);
    ondas.forEach((o, i) => {
      if (noAr) o.style.opacity = .3 + .7 * Math.max(0, Math.min(1, voz * 3.2 - i));
      else o.style.opacity = '';
    });
    bola.style.transform = voz > .01 ? `scale(${1 + voz * .05})` : '';
    if (noAr || voz > .01) quadro = requestAnimationFrame(animar);
  }

  botao.addEventListener('click', () => {
    noAr = !noAr;
    raiz.classList.toggle('no-ar', noAr);
    botao.setAttribute('aria-pressed', noAr);
    estado.textContent = noAr ? 'No ar (demonstração)' : 'Toque no microfone para ver';
    document.querySelector('meta[name=theme-color]').content = noAr ? '#FF5A3C' : '#E8EFEE';
    cancelAnimationFrame(quadro);
    if (!parado.matches) { inicio = performance.now(); quadro = requestAnimationFrame(animar); }
  });

  // QR code para quem abriu no computador
  (async () => {
    let endereco = location.origin + location.pathname;
    if (/^(localhost|127\.)/.test(location.hostname)) {
      try { endereco = (await (await fetch('endereco')).text()).trim(); } catch { return; }
    }
    if (!/^https?:\/\//.test(endereco)) return;
    const m = gerarQR(endereco);
    if (!m) return;
    const n = m.length + 8;
    const d = m.flatMap((linha, l) => linha.map((x, c) => x ? `M${c + 4} ${l + 4}h1v1h-1z` : '')).join('');
    $('qr-desenho').innerHTML = `<svg viewBox="0 0 ${n} ${n}" role="img" aria-label="QR code desta página"><path fill="#10282D" shape-rendering="crispEdges" d="${d}"/></svg>`;
    $('qr-endereco').textContent = endereco.replace(/^https?:\/\/|\/$/g, '');
    $('qr').hidden = false;
  })();
})();
