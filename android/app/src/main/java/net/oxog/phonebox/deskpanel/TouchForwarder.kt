package net.oxog.phonebox.deskpanel

/**
 * Forwards touch coordinates (normalized 0..1) to the agent as JSON.
 */
class TouchForwarder {
    fun toJson(x: Float, y: Float, action: String): String =
        """{"x":$x,"y":$y,"action":"$action"}"""
}
