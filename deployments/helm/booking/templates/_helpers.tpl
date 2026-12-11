{{- define "booking.selector" -}}
app.kubernetes.io/name: {{ .name }}
app.kubernetes.io/instance: {{ .release }}
{{- end -}}

{{- define "booking.httpProbe" -}}
httpGet:
  path: {{ . }}
  port: http
timeoutSeconds: 5
{{- end -}}

{{- define "booking.storageClass" -}}
{{- if . }}
storageClassName: {{ . | quote }}
{{- end }}
{{- end -}}
