package app.alo;

import android.animation.ValueAnimator;
import android.annotation.SuppressLint;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.os.SystemClock;
import android.view.MotionEvent;
import android.view.View;
import android.view.accessibility.AccessibilityNodeInfo;

/**
 * O botão do microfone, que também é a marca do app: a bola é o "ô" e o acento são as ondas do Wi-Fi.
 * Procurando, as ondas correm; conectado, sobra só o acento e um anel convida a tocar; no ar, elas seguem a voz.
 */
@SuppressLint("ViewConstructor")
final class OrbView extends View {
    static final int MIST = 0xFFE8EFEE, INK = 0xFF10282D, PETROL = 0xFF17454E, CORAL = 0xFFFF5A3C;

    enum Mode { SEARCHING, READY, LIVE, MUTED } // no mudo tudo apaga e um risco corta o microfone

    interface Level { float get(); }

    private static final float[] ARCS = {33, 63, 93};
    private static final float HALF_SPAN = 38, RADIUS = 86;

    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Path mic = new Path();
    private final RectF box = new RectF();
    private final Level level;
    private final long started = SystemClock.uptimeMillis();
    private Mode mode = Mode.SEARCHING;
    private float live, ready, voice, press, cut; // 0..1, sempre suavizados
    private long lastFrame;

    OrbView(Context context, Level level) {
        super(context);
        this.level = level;
        setFocusable(true);
        // Mesmo desenho do ícone do PC, numa grade de 24 x 24
        mic.addRoundRect(9, 3, 15, 14, 3, 3, Path.Direction.CW);
        mic.moveTo(6, 11);
        mic.arcTo(6, 5, 18, 17, 180, -180, false);
        mic.moveTo(12, 17);
        mic.lineTo(12, 21);
        mic.moveTo(9, 21);
        mic.lineTo(15, 21);
    }

    void show(Mode m) {
        if (mode == m) return;
        mode = m;
        setClickable(m != Mode.SEARCHING);
        invalidate();
    }

    private float density() {
        // Encolhe em telas baixas para nunca cortar as ondas
        float dp = getResources().getDisplayMetrics().density;
        float needed = 2 * RADIUS + ARCS[2] + 40;
        return Math.min(dp, Math.min(getHeight() / needed, getWidth() / (2 * RADIUS + 60)));
    }

    private float centerY(float dp) { return getHeight() / 2f + ARCS[2] / 2 * dp; }

    @Override protected void onDraw(Canvas canvas) {
        long now = SystemClock.uptimeMillis();
        float dt = lastFrame == 0 ? 0.016f : Math.min(0.1f, (now - lastFrame) / 1000f);
        lastFrame = now;
        boolean animate = ValueAnimator.areAnimatorsEnabled();

        float liveGoal = mode == Mode.LIVE ? 1 : 0, readyGoal = mode == Mode.SEARCHING ? 0 : 1;
        float voiceGoal = mode == Mode.LIVE ? level.get() : 0, pressGoal = isPressed() ? 1 : 0;
        live = animate ? toward(live, liveGoal, dt * 14) : liveGoal;
        ready = animate ? toward(ready, readyGoal, dt * 10) : readyGoal;
        press = animate ? toward(press, pressGoal, dt * 24) : pressGoal;
        float cutGoal = mode == Mode.MUTED ? 1 : 0;
        cut = animate ? toward(cut, cutGoal, dt * 14) : cutGoal;
        float strong = ready * (1 - cut);
        voice = toward(voice, voiceGoal, dt * (voiceGoal > voice ? 28 : 9));

        float dp = density(), cx = getWidth() / 2f, cy = centerY(dp);
        float seconds = (now - started) / 1000f;
        paint.setStrokeCap(Paint.Cap.ROUND);
        paint.setStrokeJoin(Paint.Join.ROUND);

        paint.setStyle(Paint.Style.STROKE);
        paint.setStrokeWidth(12 * dp);
        int wave = mix(PETROL, Color.WHITE, live);
        for (int i = 0; i < ARCS.length; i++) {
            float searching = animate ? 0.12f + 0.6f * pulse(seconds / 1.6f - i * 0.16f) : 0.35f;
            float calm = i == 0 ? lerp(1, 0.1f, cut) : 0.1f;
            float talking = 0.3f + 0.7f * clamp(voice * 3.2f - i);
            float alpha = lerp(lerp(searching, calm, ready), talking, live);
            float r = (RADIUS + ARCS[i] + voice * 5 * (i + 1)) * dp;
            paint.setColor(wave);
            paint.setAlpha(Math.round(255 * clamp(alpha)));
            box.set(cx - r, cy - r, cx + r, cy + r);
            canvas.drawArc(box, 270 - HALF_SPAN, 2 * HALF_SPAN, false, paint);
        }

        if (mode == Mode.READY && animate) { // falta ligar o microfone
            float t = seconds / 1.8f % 1;
            paint.setStrokeWidth(4 * dp);
            paint.setColor(PETROL);
            paint.setAlpha(Math.round(255 * 0.45f * ready * (1 - t)));
            canvas.drawCircle(cx, cy, (RADIUS + 24 * t) * dp, paint);
            postInvalidateOnAnimation();
        }

        float r = (RADIUS + voice * 4) * dp * (1 - 0.05f * press);
        paint.setStyle(Paint.Style.FILL);
        paint.setColor(mix(mix(MIST, PETROL, 0.14f + 0.86f * strong), Color.WHITE, live));
        canvas.drawCircle(cx, cy, r, paint);

        float scale = 3.2f * dp * (1 - 0.05f * press);
        canvas.save();
        canvas.translate(cx - 12 * scale, cy - 12 * scale);
        canvas.scale(scale, scale);
        paint.setStyle(Paint.Style.STROKE);
        paint.setStrokeWidth(2);
        paint.setColor(mix(mix(PETROL, MIST, strong), CORAL, live));
        canvas.drawPath(mic, paint);
        if (cut > 0.01f) {
            float end = 4.5f + 15 * cut;
            paint.setStrokeWidth(5); // contorno da cor da bola, para o risco se soltar do desenho
            paint.setColor(mix(mix(MIST, PETROL, 0.14f + 0.86f * strong), Color.WHITE, live));
            canvas.drawLine(4.5f, 4.5f, end, end, paint);
            paint.setStrokeWidth(2);
            paint.setColor(CORAL);
            canvas.drawLine(4.5f, 4.5f, end, end, paint);
        }
        canvas.restore();

        boolean settled = Math.abs(live - liveGoal) < 0.004f && Math.abs(ready - readyGoal) < 0.004f
            && Math.abs(press - pressGoal) < 0.004f && Math.abs(cut - cutGoal) < 0.004f && voice < 0.004f;
        if (mode == Mode.LIVE || (mode == Mode.SEARCHING && animate) || !settled) postInvalidateOnAnimation();
        else lastFrame = 0;
    }

    @SuppressLint("ClickableViewAccessibility")
    @Override public boolean onTouchEvent(MotionEvent e) {
        if (e.getActionMasked() == MotionEvent.ACTION_DOWN) {
            float dp = density();
            if (Math.hypot(e.getX() - getWidth() / 2f, e.getY() - centerY(dp)) > (RADIUS + 16) * dp) return false;
        }
        return super.onTouchEvent(e);
    }

    @Override protected void drawableStateChanged() {
        super.drawableStateChanged();
        invalidate();
    }

    @Override public void onInitializeAccessibilityNodeInfo(AccessibilityNodeInfo info) {
        super.onInitializeAccessibilityNodeInfo(info);
        info.setClassName("android.widget.Button");
        info.setEnabled(mode != Mode.SEARCHING);
    }

    static int mix(int a, int b, float t) {
        return Color.rgb(Math.round(lerp(Color.red(a), Color.red(b), t)),
            Math.round(lerp(Color.green(a), Color.green(b), t)),
            Math.round(lerp(Color.blue(a), Color.blue(b), t)));
    }

    private static float pulse(float t) { return (float) Math.pow(0.5 + 0.5 * Math.cos(2 * Math.PI * t), 3); }
    private static float toward(float v, float goal, float step) { return v + (goal - v) * Math.min(1, step); }
    private static float clamp(float v) { return Math.max(0, Math.min(1, v)); }
    private static float lerp(float a, float b, float t) { return a + (b - a) * t; }
}
