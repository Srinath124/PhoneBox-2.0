package net.oxog.phonebox.deskpanel

/**
 * Forwards touch coordinates (normalized 0..1) to the agent as JSON.
 */
class TouchForwarder {
    fun toJson(x: Float, y: Float, action: String, rotation: Int = 0): String {
        val (rx, ry) = when (rotation) {
            90 -> Pair(1f - y, x)
            180 -> Pair(1f - x, 1f - y)
            270 -> Pair(y, 1f - x)
            else -> Pair(x, y)
        }
        return """{"x":$rx,"y":$ry,"action":"$action","rotation":$rotation}"""
    }
}
