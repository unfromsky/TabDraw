package com.tabdraw.native_client

import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * StylusPacket — V2 固定長度二進位封包 (28 Bytes, Big-Endian)
 *
 * V2 封包格式（共 28 Bytes，標頭 0xAB 0xCE）：
 * ┌────────┬──────────┬──────┬──────────┬──────────────┬──────┬──────┬──────────┬──────────┬──────────┐
 * │ Header │ Seq(2B)  │ Flag │ StrokeId │ SampleTimeMs │  X   │  Y   │ Pressure │   Tilt   │ Checksum │
 * │  2B    │  uint16  │  1B  │  uint16  │    uint32    │  4B  │  4B  │    4B    │    4B    │    1B    │
 * └────────┴──────────┴──────┴──────────┴──────────────┴──────┴──────┴──────────┴──────────┴──────────┘
 *   Total: 2 + 2 + 1 + 2 + 4 + 4 + 4 + 4 + 4 + 1 = 28 Bytes
 *
 * Flag 定義：
 *   0x00 = Hover      (Air)
 *   0x01 = Down       (Touch Begin)
 *   0x02 = Move       (Touch Continue)
 *   0x03 = Up         (Touch End)
 *   0x04 = Hover Exit (Leave Range)
 */
data class StylusPacket(
    val flag: Byte,
    val x: Float,
    val y: Float,
    val pressure: Float,
    val tilt: Float,
    val strokeId: Short = 0,
    val sampleTimeMs: Int = 0
) {
    companion object {
        const val PACKET_SIZE_V1 = 22
        const val PACKET_SIZE    = 28
        const val HEADER_BYTE_0:    Byte = 0xAB.toByte()
        const val HEADER_BYTE_1_V1: Byte = 0xCD.toByte()
        const val HEADER_BYTE_1_V2: Byte = 0xCE.toByte()

        const val FLAG_HOVER:      Byte = 0x00
        const val FLAG_DOWN:       Byte = 0x01
        const val FLAG_MOVE:       Byte = 0x02
        const val FLAG_UP:         Byte = 0x03
        const val FLAG_HOVER_EXIT: Byte = 0x04

        private var seqCounter: Short = 0

        fun resetSeq() {
            synchronized(StylusPacket) {
                seqCounter = 0
            }
        }

        fun fromBytes(data: ByteArray): StylusPacket? {
            if (data.size < PACKET_SIZE_V1 || data[0] != HEADER_BYTE_0) return null
            val isV2 = (data.size >= PACKET_SIZE && data[1] == HEADER_BYTE_1_V2)
            val len = if (isV2) PACKET_SIZE else if (data[1] == HEADER_BYTE_1_V1) PACKET_SIZE_V1 else return null

            var xorVal: Byte = 0
            for (i in 0 until len - 1) xorVal = (xorVal.toInt() xor data[i].toInt()).toByte()
            if (xorVal != data[len - 1]) return null

            val buf = ByteBuffer.wrap(data, 0, len).order(ByteOrder.BIG_ENDIAN)
            buf.getShort() // header
            buf.getShort() // seq
            val flag = buf.get()
            val strokeId = if (isV2) buf.getShort() else 0
            val sampleMs = if (isV2) buf.getInt() else 0
            val x = buf.getFloat()
            val y = buf.getFloat()
            val pressure = buf.getFloat()
            val tilt = buf.getFloat()
            return StylusPacket(flag, x, y, pressure, tilt, strokeId, sampleMs)
        }
    }

    fun toBytes(): ByteArray {
        val seq = synchronized(StylusPacket) { seqCounter++ }
        val buf = ByteBuffer.allocate(PACKET_SIZE).order(ByteOrder.BIG_ENDIAN)
        buf.put(HEADER_BYTE_0)
        buf.put(HEADER_BYTE_1_V2)
        buf.putShort(seq)
        buf.put(flag)
        buf.putShort(strokeId)
        buf.putInt(sampleTimeMs)
        buf.putFloat(x)
        buf.putFloat(y)
        buf.putFloat(pressure)
        buf.putFloat(tilt)

        val arr = buf.array()
        var xorVal: Byte = 0
        for (i in 0 until PACKET_SIZE - 1) xorVal = (xorVal.toInt() xor arr[i].toInt()).toByte()
        buf.put(xorVal)

        return arr
    }
}
