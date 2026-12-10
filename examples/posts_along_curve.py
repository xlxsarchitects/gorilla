#! python3
# Gorilla Block example: posts along a curve
#
# Pick a curve or polyline for "path" when you insert the block.
# @curve   path    label="Path"
# @number  spacing min=200 max=3000 default=1000 decimals=0 label="Spacing"
# @number  size    min=20 max=200 default=80 decimals=0 label="Post size"
# @number  height  min=500 max=3000 default=1100 decimals=0 label="Height"
# @toggle  rail    default=true label="Top rail"
# @output  posts
# @output  rail
import Rhino.Geometry as rg

if path is None:
    add(rg.TextDot("Link a curve to 'path'", plane.Origin))
else:
    up = path_plane.ZAxis
    count = max(2, int(path.GetLength() // spacing) + 1)
    params = path.DivideByCount(count - 1, True)
    for t in params:
        p = path.PointAt(t)
        base = rg.Plane(p - path_plane.XAxis * size / 2 - path_plane.YAxis * size / 2, path_plane.XAxis, path_plane.YAxis)
        post = rg.Box(base, rg.Interval(0, size), rg.Interval(0, size), rg.Interval(0, height))
        add(post.ToBrep(), layer="Gorilla::Posts", output="posts")
    if rail:
        top = path.DuplicateCurve()
        top.Translate(up * height)
        add(top, layer="Gorilla::Rail", color=(40, 90, 200), output="rail")
