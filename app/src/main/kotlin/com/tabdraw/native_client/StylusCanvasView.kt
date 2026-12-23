package com.tabdraw.native_client

import android.content.Context
import android.graphics.*
import android.os.Build
import android.view.InputDevice
import android.view.MotionEvent
import android.view.View
import java.util.Locale

/**
 * StylusCanvasView — V2 硬體手寫筆事件攔截與等比例數位板畫布
 *
 * 升級重點：
 * 1. 每筆獨立遞增 strokeId (1..65535)，並附帶 Android 原始取樣時間 (eventTime / getHistoricalEventTime)
 * 2. 支援多指防手掌誤觸 + Android 11+ 常駐無緩衝派發 (SOURCE_STYLUS)
 * 3. 支援 180° 左右橫向翻轉 (sensorLandscape) 後即時重算工作區與座標維持四角正確
 */
class StylusCanvasView(
    context: Context,
    private val transmitter: UdpTransmitter
) : View(context) {

    companion object {
        private const val MAX_STROKE_SEGMENTS = 160
    }

    @Volatile var showLocalStroke: Boolean = true
        set(value) {
            field = value
            if (!value) clearStroke()
            postInvalidateOnAnimation()
        }

    private val segStartX = FloatArray(MAX_STROKE_SEGMENTS)
    private val segStartY = FloatArray(MAX_STROKE_SEGMENTS)
    private val segEndX = FloatArray(MAX_STROKE_SEGMENTS)
    private val segEndY = FloatArray(MAX_STROKE_SEGMENTS)
    private val segWidth = FloatArray(MAX_STROKE_SEGMENTS)
    private var segHead = 0
    private var segCount = 0

    // 每筆遞增 ID (1..65535，0 保留給懸浮)
    private var strokeIdCounter: Int = 0
    private var activeStrokeId: Short = 0

    private var gridLines = FloatArray(0)
    private var gridLineFloatCount = 0
    private var badgeTextCached = "🖥 TARGET MONITOR: 1920x1080 (1.78:1)"

    var hostWidth: Int = 1920
        private set
    var hostHeight: Int = 1080
        private set
    private val activeRect = RectF()

    private val outerBgPaint = Paint().apply {
        color = Color.parseColor("#07050E")
        style = Paint.Style.FILL
    }

    private val innerBgPaint = Paint().apply {
        color = Color.parseColor("#0E0B18")
        style = Paint.Style.FILL
    }

    private val borderPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.parseColor("#7C3AED")
        strokeWidth = 2.5f
        style = Paint.Style.STROKE
    }

    private val axisPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.parseColor("#38BDF8")
        strokeWidth = 2f
        style = Paint.Style.STROKE
    }

    private val gridPaint = Paint().apply {
        color = Color.parseColor("#443572")
        strokeWidth = 1.3f
        style = Paint.Style.STROKE
    }

    private val strokePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.parseColor("#FAF5FF")
        strokeCap = Paint.Cap.ROUND
        style = Paint.Style.STROKE
    }

    private val hoverPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.argb(160, 56, 189, 248)
        style = Paint.Style.FILL
    }
    private val hoverRingPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.parseColor("#38BDF8")
        strokeWidth = 2f
        style = Paint.Style.STROKE
    }

    private val badgePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.parseColor("#C084FC")
        textSize = 24f
        typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
    }

    private var lastX = 0f
    private var lastY = 0f
    private var hasLastTouch = false
    private var hoverX = 0f
    private var hoverY = 0f
    private var isHovering = false

    init {
        isFocusable = true
        isFocusableInTouchMode = true

        hostWidth = transmitter.hostWidth
        hostHeight = transmitter.hostHeight
        updateBadgeText()

        transmitter.onHostResolutionChanged = { w, h ->
            updateHostResolution(w, h)
        }
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        requestFocus()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            requestUnbufferedDispatch(InputDevice.SOURCE_STYLUS)
        }
    }

    fun updateHostResolution(w: Int, h: Int) {
        if (w > 0 && h > 0) {
            hostWidth = w
            hostHeight = h
            updateBadgeText()
            recalcActiveRect()
            invalidate()
        }
    }

    fun recalcAndInvalidate() {
        clearStroke()
        recalcActiveRect()
        invalidate()
    }

    private fun updateBadgeText() {
        val aspectVal = hostWidth.toFloat() / hostHeight.toFloat().coerceAtLeast(1f)
        badgeTextCached = String.format(Locale.US, "🖥 TARGET MONITOR: %dx%d (%.2f:1)", hostWidth, hostHeight, aspectVal)
    }

    override fun onSizeChanged(w: Int, h: Int, oldw: Int, oldh: Int) {
        super.onSizeChanged(w, h, oldw, oldh)
        if (w > 0 && h > 0) {
            clearStroke()
            recalcActiveRect()
        }
    }

    private fun recalcActiveRect() {
        val w = width.toFloat()
        val h = height.toFloat()
        if (w <= 0 || h <= 0) return

        val safeMargin = 20f * resources.displayMetrics.density
        val availW = (w - safeMargin * 2f).coerceAtLeast(100f)
        val availH = (h - safeMargin * 2f).coerceAtLeast(100f)

        val targetAspect = hostWidth.toFloat() / hostHeight.toFloat().coerceAtLeast(1f)
        val availAspect = availW / availH

        if (availAspect > targetAspect) {
            val activeW = availH * targetAspect
            val padX = (w - activeW) / 2f
            val padY = (h - availH) / 2f
            activeRect.set(padX, padY, padX + activeW, padY + availH)
        } else {
            val activeH = availW / targetAspect
            val padX = (w - availW) / 2f
            val padY = (h - activeH) / 2f
            activeRect.set(padX, padY, padX + availW, padY + activeH)
        }

        rebuildGridCache()
    }

    private fun rebuildGridCache() {
        val gridSize = 60f
        val vCount = (activeRect.width() / gridSize).toInt() + 2
        val hCount = (activeRect.height() / gridSize).toInt() + 2
        val needed = (vCount + hCount) * 4
        if (gridLines.size < needed) {
            gridLines = FloatArray(needed)
        }

        var idx = 0
        var curX = activeRect.left + (activeRect.width() % gridSize) / 2f
        while (curX < activeRect.right) {
            gridLines[idx++] = curX
            gridLines[idx++] = activeRect.top
            gridLines[idx++] = curX
            gridLines[idx++] = activeRect.bottom
            curX += gridSize
        }
        var curY = activeRect.top + (activeRect.height() % gridSize) / 2f
        while (curY < activeRect.bottom) {
            gridLines[idx++] = activeRect.left
            gridLines[idx++] = curY
            gridLines[idx++] = activeRect.right
            gridLines[idx++] = curY
            curY += gridSize
        }
        gridLineFloatCount = idx
    }

    private fun nextStrokeId(): Short {
        strokeIdCounter = (strokeIdCounter + 1) and 0xFFFF
        if (strokeIdCounter == 0) strokeIdCounter = 1
        return strokeIdCounter.toShort()
    }

    private fun findStylusPointerIndex(event: MotionEvent): Int {
        for (i in 0 until event.pointerCount) {
            val type = event.getToolType(i)
            if (type == MotionEvent.TOOL_TYPE_STYLUS || type == MotionEvent.TOOL_TYPE_ERASER) {
                return i
            }
        }
        return -1
    }

    override fun onHoverEvent(event: MotionEvent): Boolean {
        val stylusIdx = findStylusPointerIndex(event)
        if (stylusIdx < 0) {
            return super.onHoverEvent(event)
        }
        if (event.actionMasked == MotionEvent.ACTION_HOVER_ENTER) {
            requestUnbufferedDispatch(event)
        }
        processHoverBatch(event, stylusIdx)
        return true
    }

    private fun processHoverBatch(event: MotionEvent, pointerIndex: Int) {
        val historySize = event.historySize
        val rw = activeRect.width().coerceAtLeast(1f)
        val rh = activeRect.height().coerceAtLeast(1f)

        for (h in 0 until historySize) {
            val x = event.getHistoricalX(pointerIndex, h)
            val y = event.getHistoricalY(pointerIndex, h)
            val pressure = event.getHistoricalPressure(pointerIndex, h)
            val tilt = event.getHistoricalAxisValue(MotionEvent.AXIS_TILT, pointerIndex, h)
            val sampleMs = (event.getHistoricalEventTime(h) and 0xFFFFFFFFL).toInt()

            val normX = ((x - activeRect.left) / rw).coerceIn(0f, 1f)
            val normY = ((y - activeRect.top) / rh).coerceIn(0f, 1f)
            transmitter.send(StylusPacket(StylusPacket.FLAG_HOVER, normX, normY, pressure, tilt, 0, sampleMs))
        }

        val x = event.getX(pointerIndex)
        val y = event.getY(pointerIndex)
        val pressure = event.getPressure(pointerIndex)
        val tilt = event.getAxisValue(MotionEvent.AXIS_TILT, pointerIndex)
        val sampleMs = (event.eventTime and 0xFFFFFFFFL).toInt()
        val normX = ((x - activeRect.left) / rw).coerceIn(0f, 1f)
        val normY = ((y - activeRect.top) / rh).coerceIn(0f, 1f)

        when (event.actionMasked) {
            MotionEvent.ACTION_HOVER_ENTER,
            MotionEvent.ACTION_HOVER_MOVE -> {
                isHovering = true
                hoverX = x
                hoverY = y
                transmitter.send(StylusPacket(StylusPacket.FLAG_HOVER, normX, normY, pressure, tilt, 0, sampleMs))
                postInvalidateOnAnimation()
            }
            MotionEvent.ACTION_HOVER_EXIT -> {
                isHovering = false
                transmitter.send(StylusPacket(StylusPacket.FLAG_HOVER_EXIT, normX, normY, 0f, 0f, 0, sampleMs))
                postInvalidateOnAnimation()
            }
        }
    }

    override fun onTouchEvent(event: MotionEvent): Boolean {
        val stylusIdx = findStylusPointerIndex(event)
        if (stylusIdx < 0) {
            return true
        }

        val masked = event.actionMasked
        val actionIdx = event.actionIndex

        val stylusAction: Int = when (masked) {
            MotionEvent.ACTION_DOWN -> MotionEvent.ACTION_DOWN
            MotionEvent.ACTION_POINTER_DOWN -> if (actionIdx == stylusIdx) MotionEvent.ACTION_DOWN else MotionEvent.ACTION_MOVE
            MotionEvent.ACTION_UP -> MotionEvent.ACTION_UP
            MotionEvent.ACTION_POINTER_UP -> if (actionIdx == stylusIdx) MotionEvent.ACTION_UP else MotionEvent.ACTION_MOVE
            MotionEvent.ACTION_CANCEL -> MotionEvent.ACTION_CANCEL
            else -> MotionEvent.ACTION_MOVE
        }

        if (stylusAction == MotionEvent.ACTION_DOWN) {
            requestUnbufferedDispatch(event)
            activeStrokeId = nextStrokeId()
            if (isHovering) {
                isHovering = false
                postInvalidateOnAnimation()
            }
        } else if (activeStrokeId == 0.toShort() && stylusAction == MotionEvent.ACTION_MOVE) {
            activeStrokeId = nextStrokeId()
        }

        processTouchBatch(event, stylusIdx, stylusAction)

        if (stylusAction == MotionEvent.ACTION_UP || stylusAction == MotionEvent.ACTION_CANCEL) {
            activeStrokeId = 0
        }
        return true
    }

    private fun processTouchBatch(event: MotionEvent, pointerIndex: Int, stylusAction: Int) {
        val historySize = event.historySize
        val rw = activeRect.width().coerceAtLeast(1f)
        val rh = activeRect.height().coerceAtLeast(1f)
        val curStrokeId = activeStrokeId

        for (h in 0 until historySize) {
            val x = event.getHistoricalX(pointerIndex, h)
            val y = event.getHistoricalY(pointerIndex, h)
            val pressure = event.getHistoricalPressure(pointerIndex, h)
            val tilt = event.getHistoricalAxisValue(MotionEvent.AXIS_TILT, pointerIndex, h)
            val sampleMs = (event.getHistoricalEventTime(h) and 0xFFFFFFFFL).toInt()

            val normX = ((x - activeRect.left) / rw).coerceIn(0f, 1f)
            val normY = ((y - activeRect.top) / rh).coerceIn(0f, 1f)
            transmitter.send(StylusPacket(StylusPacket.FLAG_MOVE, normX, normY, pressure, tilt, curStrokeId, sampleMs))
            if (showLocalStroke) {
                recordStrokePoint(MotionEvent.ACTION_MOVE, x, y, pressure)
            }
        }

        val x = event.getX(pointerIndex)
        val y = event.getY(pointerIndex)
        val pressure = event.getPressure(pointerIndex)
        val tilt = event.getAxisValue(MotionEvent.AXIS_TILT, pointerIndex)
        val sampleMs = (event.eventTime and 0xFFFFFFFFL).toInt()
        val flag = actionToFlag(stylusAction)
        val normX = ((x - activeRect.left) / rw).coerceIn(0f, 1f)
        val normY = ((y - activeRect.top) / rh).coerceIn(0f, 1f)

        transmitter.send(StylusPacket(flag, normX, normY, pressure, tilt, curStrokeId, sampleMs))
        if (showLocalStroke) {
            recordStrokePoint(stylusAction, x, y, pressure)
            postInvalidateOnAnimation()
        }
    }

    private fun actionToFlag(action: Int): Byte = when (action) {
        MotionEvent.ACTION_DOWN -> StylusPacket.FLAG_DOWN
        MotionEvent.ACTION_MOVE -> StylusPacket.FLAG_MOVE
        MotionEvent.ACTION_UP,
        MotionEvent.ACTION_CANCEL -> StylusPacket.FLAG_UP
        else -> StylusPacket.FLAG_MOVE
    }

    private fun recordStrokePoint(action: Int, x: Float, y: Float, pressure: Float) {
        when (action) {
            MotionEvent.ACTION_DOWN -> {
                clearStroke()
                lastX = x
                lastY = y
                hasLastTouch = true
            }
            MotionEvent.ACTION_MOVE -> {
                if (!hasLastTouch) {
                    lastX = x
                    lastY = y
                    hasLastTouch = true
                    return
                }
                val writeIdx: Int
                if (segCount < MAX_STROKE_SEGMENTS) {
                    writeIdx = (segHead + segCount) % MAX_STROKE_SEGMENTS
                    segCount++
                } else {
                    writeIdx = segHead
                    segHead = (segHead + 1) % MAX_STROKE_SEGMENTS
                }
                segStartX[writeIdx] = lastX
                segStartY[writeIdx] = lastY
                segEndX[writeIdx] = x
                segEndY[writeIdx] = y
                segWidth[writeIdx] = (pressure * 20f).coerceIn(2f, 30f)
                lastX = x
                lastY = y
            }
            MotionEvent.ACTION_UP,
            MotionEvent.ACTION_CANCEL -> {
                clearStroke()
            }
        }
    }

    private fun clearStroke() {
        segHead = 0
        segCount = 0
        hasLastTouch = false
    }

    override fun onDraw(canvas: Canvas) {
        val w = width.toFloat()
        val h = height.toFloat()

        canvas.drawRect(0f, 0f, w, h, outerBgPaint)
        canvas.drawRect(activeRect, innerBgPaint)

        canvas.save()
        canvas.clipRect(activeRect)

        if (gridLineFloatCount > 0) {
            canvas.drawLines(gridLines, 0, gridLineFloatCount, gridPaint)
        }

        val midX = activeRect.centerX()
        val midY = activeRect.centerY()
        canvas.drawLine(midX, activeRect.top, midX, activeRect.bottom, axisPaint)
        canvas.drawLine(activeRect.left, midY, activeRect.right, midY, axisPaint)

        if (showLocalStroke && segCount > 0) {
            for (i in 0 until segCount) {
                val idx = (segHead + i) % MAX_STROKE_SEGMENTS
                strokePaint.strokeWidth = segWidth[idx]
                canvas.drawLine(segStartX[idx], segStartY[idx], segEndX[idx], segEndY[idx], strokePaint)
            }
        }

        canvas.restore()

        canvas.drawRect(activeRect, borderPaint)
        drawCornerBrackets(canvas, activeRect)
        canvas.drawText(badgeTextCached, activeRect.left + 16f, activeRect.top + 32f, badgePaint)

        if (isHovering) {
            canvas.drawCircle(hoverX, hoverY, 6f, hoverPaint)
            canvas.drawCircle(hoverX, hoverY, 16f, hoverRingPaint)
        }
    }

    private fun drawCornerBrackets(canvas: Canvas, r: RectF) {
        val len = 20f
        canvas.drawLine(r.left, r.top, r.left + len, r.top, axisPaint)
        canvas.drawLine(r.left, r.top, r.left, r.top + len, axisPaint)
        canvas.drawLine(r.right - len, r.top, r.right, r.top, axisPaint)
        canvas.drawLine(r.right, r.top, r.right, r.top + len, axisPaint)
        canvas.drawLine(r.left, r.bottom, r.left + len, r.bottom, axisPaint)
        canvas.drawLine(r.left, r.bottom - len, r.left, r.bottom, axisPaint)
        canvas.drawLine(r.right - len, r.bottom, r.right, r.bottom, axisPaint)
        canvas.drawLine(r.right, r.bottom - len, r.right, r.bottom, axisPaint)
    }
}
