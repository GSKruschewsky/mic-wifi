package app.alo;

import android.Manifest;
import android.animation.ArgbEvaluator;
import android.animation.ValueAnimator;
import android.app.Activity;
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
import android.widget.Button;
import android.widget.LinearLayout;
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
        root.addView(brand, row());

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
