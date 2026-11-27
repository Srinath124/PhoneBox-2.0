"""Touch coordinate mapper for virtual display."""
def map_touch(nx, ny, disp_w, disp_h, rotation=0):
    # nx,ny in 0..1
    if rotation == 0:
        return int(nx*disp_w), int(ny*disp_h)
    if rotation == 90:
        return int((1-ny)*disp_h), int(nx*disp_w)
    if rotation == 180:
        return int((1-nx)*disp_w), int((1-ny)*disp_h)
    if rotation == 270:
        return int(ny*disp_h), int((1-nx)*disp_w)
    raise ValueError("bad rotation")
