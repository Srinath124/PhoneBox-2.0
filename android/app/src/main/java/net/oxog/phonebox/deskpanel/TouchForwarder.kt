package net.oxog.phonebox.deskpanel

/**
 * Forwards touch coordinates (normalized 0..1) to the agent as JSON.
 * Rotation is reported separately and applied by the Windows side.
 */
class TouchForwarder {
    fun toJson(x: Float, y: Float, action: String, rotation: Int = 0): String {
        return """{"x":$x,"y":$y,"action":"$action","rotation":$rotation}"""
    }
}