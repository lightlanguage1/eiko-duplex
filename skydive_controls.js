// OpenSkydive control mapping over private window snapshots only. O(controls).
const { controlMap,findLabel,hit } = require('./skydive/map')
const { readFileSync } = require('node:fs')
const { controls,bounds,label } = JSON.parse(readFileSync(0,'utf8'))
const mapped = controlMap({window:'private',controls},bounds)
const unique = mapped.filter(entry => hit(mapped,entry.x,entry.y) === entry)
const selected = label ? findLabel(unique,{label}) : null
const project = ({name,role,x,y})=>({name,role,x,y})
process.stdout.write(JSON.stringify({controls:unique.map(project),selected:selected && project(selected)}))
