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
