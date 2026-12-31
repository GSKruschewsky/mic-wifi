package app.alo;

import android.Manifest;
import android.animation.ArgbEvaluator;
import android.animation.ValueAnimator;
import android.app.Activity;
import android.app.Dialog;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.ServiceConnection;
import android.content.pm.PackageManager;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.content.res.ColorStateList;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.IBinder;
import android.os.SystemClock;
import android.provider.Settings;
import android.view.Gravity;
import android.view.HapticFeedbackConstants;
import android.view.View;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.ImageButton;
import android.widget.LinearLayout;
import android.widget.SeekBar;
import android.widget.Switch;
import android.widget.TextView;

/** A única tela do app. */
public final class MainActivity extends Activity implements ServiceConnection {
    private static final int ASK_MIC = 1;

    private MicService service;
    private OrbView orb;
    private LinearLayout root;
    private TextView title, detail, note;
    private Button yes, no, mute;
    private boolean unmutes; // o que o botão de mudo faz agora, igual ao que está escrito nele
    private long muteDrawn;
    private final ColorDrawable background = new ColorDrawable(OrbView.MIST);
    private ValueAnimator painting;
    private int painted = OrbView.MIST;
    private boolean denied;
    private Dialog panel; // os ajustes do microfone; só é montado no primeiro toque
    private SeekBar volume;
    private TextView volumeNow;
    private Switch noise;
    private boolean sliding; // com o dedo no volume, quem manda na barra é a pessoa, não o PC

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        build();
        setContentView(root);
        fillScreen();
        render();
    }

    @Override protected void onStart() {
        super.onStart();
        if (canRecord()) denied = false; // voltou das configurações com a permissão dada
        bindService(new Intent(this, MicService.class), this, Context.BIND_AUTO_CREATE);
    }

    @Override protected void onStop() {
        super.onStop();
        if (service != null) service.setListener(null);
        service = null;
        unbindService(this);
    }

    @Override protected void onDestroy() {
        if (panel != null) panel.dismiss(); // a janela do painel não pode sobrar depois da tela
        super.onDestroy();
    }

    @Override public void onServiceConnected(ComponentName name, IBinder binder) {
        service = ((MicService.Local) binder).service();
        service.setListener(this::render);
        render();
    }

    @Override public void onServiceDisconnected(ComponentName name) {
        service = null;
        render();
    }

    private void tapMic() {
        if (service == null) return;
        orb.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY);
        if (service.isOn()) { service.end(); return; }
        if (canRecord()) { MicService.turnOn(this); return; }
        requestPermissions(Build.VERSION.SDK_INT >= 33
            ? new String[] {Manifest.permission.RECORD_AUDIO, Manifest.permission.POST_NOTIFICATIONS}
            : new String[] {Manifest.permission.RECORD_AUDIO}, ASK_MIC);
    }

    @Override public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        if (code != ASK_MIC || results.length == 0) return;
        denied = !canRecord();
        if (!denied && service != null) MicService.turnOn(this);
        render();
    }

    private boolean canRecord() {
        return checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED;
    }

    private void render() {
        Link link = service == null ? null : service.link();
        Link.State state = link == null ? Link.State.SEARCHING : link.state();
        String computer = link == null ? "" : link.computer();
        String ip = link == null ? null : link.localIp();
        boolean on = service != null && service.isOn(), connected = state == Link.State.CONNECTED;
        boolean asking = state == Link.State.ASKING, blocked = denied && connected && !on;
        boolean waiting = connected && !on && !blocked; // só falta a pessoa ligar o microfone
        // O PC avisa quando não consegue ouvir (falta criar o microfone lá, por exemplo): as duas telas dizem o mesmo.
        int pc = connected ? link.pcStatus() : 0;
        boolean deaf = pc != 0;

        if (asking) text(getString(R.string.ask, computer), getString(R.string.ask_detail));
        // Com o microfone desligado, o que falta no próprio celular (permissão, microfone que não ligou) vem primeiro.
        else if (deaf && (on || !(blocked || service.hasFailed())))
            text(getString(pc == 1 ? R.string.pc_missing : R.string.pc_busy),
                // "a voz começa sozinha" só quando é verdade: ligado, sem mudo, e o PC ainda pode ficar pronto
                getString(on && !service.isMuted() && pc <= 2 ? R.string.pc_detail_on : R.string.pc_detail, computer));
        else if (connected && service.isMuted()) text(getString(R.string.muted), getString(R.string.muted_detail, computer));
        else if (on && service.isMuted()) text(getString(R.string.reconnecting), getString(R.string.muted_reconnecting));
        else if (on && connected) text(getString(R.string.live), getString(R.string.live_detail, computer));
        else if (on) text(getString(R.string.reconnecting), getString(R.string.reconnecting_detail));
        else if (blocked) text(getString(R.string.denied), getString(R.string.denied_detail));
        else if (connected && service.hasFailed()) text(getString(R.string.failed), getString(R.string.failed_detail));
        else if (connected) text(getString(R.string.ready), getString(R.string.ready_detail, computer));
        else if (link != null && ip == null) text(getString(R.string.no_wifi), getString(R.string.no_wifi_detail));
        else text(getString(R.string.searching), getString(R.string.searching_detail));

        yes.setVisibility(asking || blocked || waiting ? View.VISIBLE : View.INVISIBLE);
        no.setVisibility(asking ? View.VISIBLE : blocked || waiting ? View.GONE : View.INVISIBLE);
        yes.setText(blocked ? R.string.open_settings : waiting ? R.string.turn_on : R.string.connect);
        note.setText(on ? getString(R.string.tap_to_stop)
            : !connected && !asking && ip != null ? getString(R.string.my_ip, ip) : "");

        boolean muted = on && service.isMuted();
        // Laranja só quando o PC também está: conectado, ouvindo e sem mudo.
        boolean heard = on && connected && !deaf;
        // Ligado mas fora do ar, o microfone continua tocável (para desligar): por isso READY, e não SEARCHING.
        orb.show(muted && !deaf ? OrbView.Mode.MUTED : heard ? OrbView.Mode.LIVE
            : on || connected ? OrbView.Mode.READY : OrbView.Mode.SEARCHING);
        orb.setContentDescription(getString(on ? R.string.turn_off : R.string.turn_on));
        paint(heard && !muted ? OrbView.CORAL : OrbView.MIST);

        boolean canMute = on && !asking && !deaf; // ocupa a linha dos outros dois botões
        if (canMute != (mute.getVisibility() == View.VISIBLE) || muted != unmutes) muteDrawn = SystemClock.uptimeMillis();
        unmutes = muted;
        mute.setVisibility(canMute ? View.VISIBLE : View.GONE);
        mute.setText(muted ? R.string.unmute : R.string.mute);
        if (canMute) { yes.setVisibility(View.GONE); no.setVisibility(View.GONE); }

        // O painel aberto acompanha o que a pessoa muda no PC
        if (panel != null && link != null) {
            String percent = getString(R.string.percent, link.volume() * 10);
            if (!percent.contentEquals(volumeNow.getText())) volumeNow.setText(percent);
            if (Build.VERSION.SDK_INT >= 30) volume.setStateDescription(percent); // senão o leitor de tela diz "50%" para 300%
            if (!sliding) volume.setProgress(link.volume() - Link.VOLUME_MIN);
            noise.setChecked(link.noise());
        }
    }

    private void text(String head, String more) {
        if (!head.contentEquals(title.getText())) title.setText(head);
        if (!more.contentEquals(detail.getText())) detail.setText(more);
    }

    private void paint(int color) {
        if (painted == color) return;
        painted = color;
        if (painting != null) painting.cancel();
        painting = ValueAnimator.ofObject(new ArgbEvaluator(), background.getColor(), color);
        painting.setDuration(220);
        painting.addUpdateListener(a -> background.setColor((int) a.getAnimatedValue()));
        painting.start();
    }

    /** O botão principal: aceita o computador, liga o microfone ou abre as configurações, conforme a tela. */
    private void answer() {
        if (service == null) return;
        Link link = service.link();
        boolean accepting = link.state() == Link.State.ASKING;
        if (accepting) link.answer(true);
        if (link.state() != Link.State.CONNECTED || service.isOn()) return;
        // Quem aceita o computador quer falar: o microfone liga em seguida, sem outro toque.
        if (!denied) tapMic();
        else if (!accepting) startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", getPackageName(), null)));
    }

    /** A cor da tela vai até atrás das barras do sistema: "No ar" tem que ser impossível de não ver. */
    @SuppressWarnings("deprecation") // o jeito antigo é o único antes do Android 11
    private void fillScreen() {
        Window w = getWindow();
        if (Build.VERSION.SDK_INT >= 30) {
            w.setDecorFitsSystemWindows(false);
            int dark = WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS | WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;
            w.getInsetsController().setSystemBarsAppearance(dark, dark);
        } else {
            w.getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LAYOUT_STABLE | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION | View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR
                | View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR);
        }
        if (Build.VERSION.SDK_INT >= 29) {
            w.setNavigationBarContrastEnforced(false);
            root.setForceDarkAllowed(false);
        }
    }

    @SuppressWarnings("deprecation")
    private void build() {
        root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setGravity(Gravity.CENTER_HORIZONTAL);
        root.setBackground(background);
        root.setOnApplyWindowInsetsListener((v, insets) -> {
            if (Build.VERSION.SDK_INT >= 30) {
                android.graphics.Insets i = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                v.setPadding(i.left + dp(24), i.top + dp(16), i.right + dp(24), i.bottom + dp(16));
            } else {
                v.setPadding(insets.getSystemWindowInsetLeft() + dp(24), insets.getSystemWindowInsetTop() + dp(16),
                    insets.getSystemWindowInsetRight() + dp(24), insets.getSystemWindowInsetBottom() + dp(16));
            }
            return insets;
        });

        TextView brand = label(22, true);
        brand.setText(R.string.app_name);
        brand.setGravity(Gravity.START);
        ImageButton adjust = new ImageButton(this);
        adjust.setImageResource(R.drawable.ic_ajustes);
        adjust.setContentDescription(getString(R.string.adjustments));
        GradientDrawable round = new GradientDrawable();
        round.setShape(GradientDrawable.OVAL);
        round.setColor(0xFFFFFFFF);
        adjust.setBackground(new RippleDrawable(ColorStateList.valueOf(0x2210282D), null, round));
        adjust.setPadding(0, 0, 0, 0);
        adjust.setOnClickListener(v -> openPanel());
        LinearLayout top = new LinearLayout(this);
        top.setGravity(Gravity.CENTER_VERTICAL);
        top.addView(brand, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        top.addView(adjust, new LinearLayout.LayoutParams(dp(48), dp(48)));
        // O botão é maior que o desenho dele (48dp para o dedo, 24dp para o olho). As margens negativas deixam a marca
        // onde sempre esteve e o desenho alinhado com a borda dos botões de baixo.
        LinearLayout.LayoutParams first = row();
        first.topMargin = -dp(9);
        first.setMarginEnd(-dp(12));
        first.gravity = Gravity.START; // centralizada, uma linha mais larga que a tela escaparia pelos dois lados
        root.setClipToPadding(false);
        root.addView(top, first);

        orb = new OrbView(this, () -> service == null ? 0 : service.level());
        orb.setOnClickListener(v -> tapMic());
        orb.setClickable(false);
        root.addView(orb, new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1));

        title = label(28, true);
        title.setMinLines(2); // reserva o espaço: o botão não pula quando o texto muda
        title.setGravity(Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL);
        title.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        root.addView(title, row());

        detail = label(16, false);
        detail.setMinLines(2);
        detail.setPadding(0, dp(8), 0, 0);
        root.addView(detail, row());

        LinearLayout buttons = new LinearLayout(this);
        no = button(false);
        no.setText(R.string.not_now);
        no.setOnClickListener(v -> { if (service != null) service.link().answer(false); });
        yes = button(true);
        yes.setOnClickListener(v -> answer());
        LinearLayout.LayoutParams left = new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1);
        left.setMarginEnd(dp(12));
        buttons.addView(no, left);
        buttons.addView(yes, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        mute = button(true);
        mute.setOnClickListener(v -> {
            // Um toque duplo no botão que estava aqui antes não vale para este
            if (service != null && service.isOn() && SystemClock.uptimeMillis() - muteDrawn > 500) service.setMuted(!unmutes);
        });
        buttons.addView(mute, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        LinearLayout.LayoutParams space = row();
        space.topMargin = dp(16);
        root.addView(buttons, space);

        note = label(14, false);
        LinearLayout.LayoutParams last = row();
        last.topMargin = dp(12);
        root.addView(note, last);
    }

    private void openPanel() {
        if (service == null) return;
        if (panel == null) buildPanel();
        render(); // os valores de agora, antes de o painel aparecer
        panel.show();
    }

    /** Os ajustes do microfone, num painel que sobe do pé da tela e fecha com um toque fora ou com o Voltar. */
    private void buildPanel() {
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(dp(24), dp(24), dp(24), dp(24));

        TextView head = line(20, R.string.adjustments_title);
        head.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        box.addView(head, row());

        LinearLayout numbers = new LinearLayout(this);
        numbers.addView(line(16, R.string.volume), new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        volumeNow = label(16, false);
        numbers.addView(volumeNow);
        LinearLayout.LayoutParams space = row();
        space.topMargin = dp(20);
        box.addView(numbers, space);

        volume = new SeekBar(this);
        volume.setMax(Link.VOLUME_MAX - Link.VOLUME_MIN);
        volume.setContentDescription(getString(R.string.volume));
        volume.setPadding(dp(10), dp(12), dp(10), dp(12)); // a barra quase da largura do texto, e 48dp de altura para o dedo
        volume.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            @Override public void onProgressChanged(SeekBar bar, int progress, boolean fromUser) {
                // Vale enquanto arrasta, não só ao soltar: a pessoa ouve o volume mudar
                if (fromUser && service != null) service.setVolume(Link.VOLUME_MIN + progress);
            }

            @Override public void onStartTrackingTouch(SeekBar bar) { sliding = true; }

            @Override public void onStopTrackingTouch(SeekBar bar) {
                sliding = false;
                render(); // se o PC mexeu no volume enquanto o dedo estava na barra, ela vai para o valor que vale
            }
        });
        box.addView(volume, row());

        noise = new Switch(this);
        noise.setText(R.string.noise);
        noise.setTextSize(16);
        noise.setTextColor(OrbView.INK);
        noise.setMinHeight(dp(48));
        noise.setGravity(Gravity.CENTER_VERTICAL);
        noise.setOnCheckedChangeListener((v, on) -> {
            // Também é chamado quando é o render que acerta a chave; aí o valor já é o que vale e nada é pedido
            if (service != null && on != service.link().noise()) service.setNoise(on);
        });
        box.addView(noise, row());
        box.addView(line(14, R.string.noise_detail), row());

        space = row();
        space.topMargin = dp(20);
        box.addView(line(14, R.string.adjustments_note), space);

        GradientDrawable sheet = new GradientDrawable();
        sheet.setColor(0xFFFFFFFF);
        sheet.setCornerRadii(new float[] {dp(24), dp(24), dp(24), dp(24), 0, 0, 0, 0});
        panel = new Dialog(this);
        panel.requestWindowFeature(Window.FEATURE_NO_TITLE);
        panel.setContentView(box);
        panel.setCanceledOnTouchOutside(true);
        // Uma janela solta como esta o Android já põe acima da barra de navegação
        Window w = panel.getWindow();
        if (Build.VERSION.SDK_INT >= 29) w.getDecorView().setForceDarkAllowed(false); // claro como a tela de trás, em qualquer aparelho
        w.setBackgroundDrawable(sheet);
        w.setGravity(Gravity.BOTTOM);
        w.setLayout(WindowManager.LayoutParams.MATCH_PARENT, WindowManager.LayoutParams.WRAP_CONTENT);
        w.addFlags(WindowManager.LayoutParams.FLAG_DIM_BEHIND);
        w.setDimAmount(0.4f);
        w.setWindowAnimations(android.R.style.Animation_InputMethod); // sobe do pé da tela, como o teclado
    }

    /** Um texto do painel de ajustes, que é todo alinhado à esquerda. */
    private TextView line(int sp, int text) {
        TextView t = label(sp, false);
        t.setGravity(Gravity.START);
        t.setText(text);
        return t;
    }

    private TextView label(int sp, boolean strong) {
        TextView t = new TextView(this);
        t.setTextSize(sp);
        t.setTextColor(OrbView.INK);
        t.setGravity(Gravity.CENTER_HORIZONTAL);
        if (strong) t.setTypeface(Typeface.create("sans-serif-medium", Typeface.BOLD));
        return t;
    }

    private Button button(boolean primary) {
        Button b = new Button(this);
        b.setAllCaps(false);
        b.setTextSize(16);
        b.setMinHeight(dp(52));
        b.setStateListAnimator(null);
        b.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        b.setTextColor(primary ? 0xFFFFFFFF : OrbView.INK);
        GradientDrawable shape = new GradientDrawable();
        shape.setCornerRadius(dp(16));
        shape.setColor(primary ? OrbView.PETROL : 0x1A10282D);
        b.setBackground(new RippleDrawable(ColorStateList.valueOf(primary ? 0x33FFFFFF : 0x2210282D), shape, null));
        return b;
    }

    private LinearLayout.LayoutParams row() {
        return new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
    }

    private int dp(float v) { return Math.round(v * getResources().getDisplayMetrics().density); }
}
