#! python3
# Gorilla Block script
#
# Inputs, shown on the Gorilla Block page in Rhino's Properties panel:
# @number width   min=400 max=1200 default=900 decimals=0 label="Width"
# @number height  min=1000 max=2600 default=2100 decimals=0 label="Height"
# @number depth   min=20 max=200 default=60 decimals=0 label="Depth"
# @toggle outline default=true label="Outline"
#
# Outputs (each can be switched off or put on a layer in Gorilla Settings):
# @output panel
# @output lines
#
# Also available: plane (the block's plane) and
#   add(geometry, layer=None, name=None, color=None, output='Output')
import Rhino.Geometry as rg

box = rg.Box(plane, rg.Interval(0, width), rg.Interval(0, depth), rg.Interval(0, height))
add(box.ToBrep(), layer="Gorilla::Panel", output="panel")

if outline:
    front = rg.Plane(plane.Origin, plane.XAxis, plane.ZAxis)
    rect = rg.Rectangle3d(front, width, height)
    add(rect.ToPolyline().ToPolylineCurve(), layer="Gorilla::Lines", color=(220, 40, 40), output="lines")
